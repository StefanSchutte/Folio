using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Folio.Core.Services;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace Folio.Writer.Core.AuthorStudio;

/// <summary>
/// Atticus / Vellum-class 1-Click Book Compile Engine & .fbook Serializer (zero new NuGet packages):
/// - Atomic .fbook JSON project save/load
/// - Spec-compliant EPUB 3.0 compiler (mimetype uncompressed, container.xml, content.opf, nav.xhtml, toc.ncx, CSS themes)
/// - KDP / IngramSpark Print-Ready Trade Paperback PDF compiler (5x8, 5.5x8.5, 6x9, A5, A4, mirrored gutters, drop caps, running headers)
/// - Standard Literary Agent Manuscript .docx compiler (Shunn Format: 12pt Courier, double-spaced, rounded word count, # scene breaks)
/// </summary>
public static class BookCompileEngine
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static void SaveFbook(BookProject book, string destinationPath)
    {
        var full = Path.GetFullPath(destinationPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full) ?? ".");
        var tmp = full + ".folio.tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(book, JsonOptions), new UTF8Encoding(false));
        File.Move(tmp, full, overwrite: true);
    }

    public static BookProject LoadFbook(string filePath)
    {
        var json = File.ReadAllText(filePath, Encoding.UTF8);
        return JsonSerializer.Deserialize<BookProject>(json, JsonOptions)
            ?? throw new InvalidDataException("Invalid .fbook manuscript project file.");
    }

    private sealed record CompiledChapter(string Title, List<string> SceneContents);

    private static List<CompiledChapter> GroupIntoChapters(BookProject book)
    {
        var chapters = new List<CompiledChapter>();
        CompiledChapter? current = null;
        foreach (var node in book.ActiveManuscriptNodes)
        {
            if (node.Kind == BookNodeKind.Chapter)
            {
                current = new CompiledChapter(node.Title, []);
                chapters.Add(current);
            }
            else if (node.Kind is BookNodeKind.FrontMatter or BookNodeKind.BackMatter)
            {
                var standalone = new CompiledChapter(node.Title, string.IsNullOrWhiteSpace(node.Content) ? [] : [node.Content]);
                chapters.Add(standalone);
                current = null;
            }
            else if (node.Kind == BookNodeKind.Scene)
            {
                if (current is null)
                {
                    current = new CompiledChapter(node.Title, []);
                    chapters.Add(current);
                }
                if (!string.IsNullOrWhiteSpace(node.Content))
                    current.SceneContents.Add(node.Content);
            }
        }
        if (chapters.Count == 0)
            chapters.Add(new CompiledChapter("Chapter 1", [""]));
        return chapters;
    }

    /// <summary>
    /// Compiles the book into a spec-compliant EPUB 3.0 ebook archive using built-in System.IO.Compression.
    /// </summary>
    public static void CompileToEpub(BookProject book, string destinationPath)
    {
        var full = Path.GetFullPath(destinationPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full) ?? ".");
        var tmp = full + ".folio.tmp";
        var chapters = GroupIntoChapters(book);
        var uid = $"urn:uuid:{Guid.NewGuid()}";
        var lang = string.IsNullOrWhiteSpace(book.Compile.Language) ? "en" : book.Compile.Language;

        if (File.Exists(tmp)) File.Delete(tmp);
        using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
        {
            // 1. mimetype MUST be the very first entry and stored uncompressed per EPUB 3.0 spec
            var mimeEntry = zip.CreateEntry("mimetype", CompressionLevel.NoCompression);
            using (var sw = new StreamWriter(mimeEntry.Open(), new ASCIIEncoding()))
                sw.Write("application/epub+zip");

            void AddEntry(string path, string content)
            {
                var e = zip.CreateEntry(path, CompressionLevel.Optimal);
                using var sw = new StreamWriter(e.Open(), new UTF8Encoding(false));
                sw.Write(content);
            }

            // 2. META-INF/container.xml
            AddEntry("META-INF/container.xml", """
                <?xml version="1.0" encoding="UTF-8"?>
                <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                  <rootfiles>
                    <rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/>
                  </rootfiles>
                </container>
                """);

            // 3. CSS Book Theme + Granular Typography
            var cssFont = !string.IsNullOrWhiteSpace(book.Compile.BodyFont)
                ? book.Compile.BodyFont switch
                {
                    "Inter" or "Segoe UI" or "Sans" => "system-ui, -apple-system, 'Segoe UI', sans-serif",
                    "Times New Roman" => "'Times New Roman', Georgia, serif",
                    "Palatino" => "'Palatino Linotype', 'Book Antiqua', Palatino, serif",
                    "Garamond" => "Garamond, 'EB Garamond', Georgia, serif",
                    _ => "Georgia, 'Palatino Linotype', serif"
                }
                : book.Compile.ThemeName switch
                {
                    "Modern Thriller" => "system-ui, -apple-system, sans-serif",
                    "Non-Fiction Trade" => "Georgia, 'Palatino Linotype', serif",
                    "Academic Monograph" => "'Times New Roman', Georgia, serif",
                    _ => "'Palatino Linotype', Georgia, 'Times New Roman', serif"
                };
            var fontSizePt = Math.Clamp(book.Compile.BodyFontSizePt, 8.5, 16.0);
            var lineSpacing = Math.Clamp(book.Compile.LineSpacing, 1.1, 2.2);
            var indentEm = Math.Round(Math.Clamp(book.Compile.FirstLineIndentPt, 0, 36) / fontSizePt, 2);
            var dropCapCss = book.Compile.UseDropCaps
                ? "p.first::first-letter { float: left; font-size: 3.1em; line-height: 0.85; padding-right: 6px; font-weight: bold; }"
                : "";
            AddEntry("OEBPS/style.css", $$"""
                body { font-family: {{cssFont}}; font-size: {{fontSizePt.ToString("0.#", CultureInfo.InvariantCulture)}}pt; line-height: {{lineSpacing.ToString("0.##", CultureInfo.InvariantCulture)}}; margin: 5%; color: #1c1917; }
                h1.book-title { text-align: center; font-size: 2.2em; margin-top: 2.4em; letter-spacing: 0.04em; }
                p.subtitle { text-align: center; font-style: italic; color: #57534e; margin-top: 0.4em; }
                p.author { text-align: center; margin-top: 2.5em; text-transform: uppercase; letter-spacing: 0.14em; font-size: 0.95em; }
                h1.chapter { text-align: center; font-size: 1.55em; margin: 2em 0 1.4em 0; page-break-before: always; letter-spacing: 0.05em; }
                h2.subhead { font-size: 1.15em; margin: 1.4em 0 0.6em 0; font-weight: bold; }
                blockquote { margin: 1em 2em; font-style: italic; border-left: 2px solid #a8a29e; padding-left: 1em; color: #44403c; }
                p { text-indent: {{indentEm.ToString("0.##", CultureInfo.InvariantCulture)}}em; margin: 0 0 0.45em 0; text-align: justify; }
                p.first { text-indent: 0; }
                p.ornament { text-align: center; text-indent: 0; margin: 1.4em 0; letter-spacing: 0.3em; color: #78716c; }
                p.dedication, p.epigraph { text-align: center; font-style: italic; text-indent: 0; margin-top: 3em; color: #44403c; }
                p.copyright { text-align: center; font-size: 0.85em; text-indent: 0; color: #57534e; margin-top: 1.2em; }
                div.cover { text-align: center; margin: 0; padding: 0; }
                div.cover img { max-width: 100%; max-height: 95vh; }
                {{dropCapCss}}
                """);

            // 4. Optional Cover Image + Title / Copyright / Front & Back Matter
            var manifestItems = new StringBuilder();
            var spineItems = new StringBuilder();
            var navItems = new StringBuilder();
            var ncxPoints = new StringBuilder();
            var playOrder = 1;

            manifestItems.AppendLine("    <item id=\"style\" href=\"style.css\" media-type=\"text/css\"/>");
            manifestItems.AppendLine("    <item id=\"nav\" href=\"nav.xhtml\" media-type=\"application/xhtml+xml\" properties=\"nav\"/>");
            manifestItems.AppendLine("    <item id=\"ncx\" href=\"toc.ncx\" media-type=\"application/x-dtbncx+xml\"/>");

            if (!string.IsNullOrWhiteSpace(book.Compile.CoverImagePath) && File.Exists(book.Compile.CoverImagePath))
            {
                var ext = Path.GetExtension(book.Compile.CoverImagePath).ToLowerInvariant();
                var (coverName, mime) = ext is ".jpg" or ".jpeg" ? ("cover.jpg", "image/jpeg") : ("cover.png", "image/png");
                var coverEntry = zip.CreateEntry($"OEBPS/{coverName}", CompressionLevel.Optimal);
                using (var cs = coverEntry.Open())
                using (var fs = File.OpenRead(book.Compile.CoverImagePath))
                    fs.CopyTo(cs);
                manifestItems.AppendLine(CultureInfo.InvariantCulture, $"    <item id=\"cover-img\" href=\"{coverName}\" media-type=\"{mime}\" properties=\"cover-image\"/>");
                AddEntry("OEBPS/cover.xhtml", $"""
                    <?xml version="1.0" encoding="UTF-8"?>
                    <!DOCTYPE html>
                    <html xmlns="http://www.w3.org/1999/xhtml" xml:lang="{lang}">
                    <head><title>Cover</title><link rel="stylesheet" href="style.css" type="text/css"/></head>
                    <body><div class="cover"><img src="{coverName}" alt="{WebUtility.HtmlEncode(book.Title)}"/></div></body></html>
                    """);
                manifestItems.AppendLine("    <item id=\"cover\" href=\"cover.xhtml\" media-type=\"application/xhtml+xml\"/>");
                spineItems.AppendLine("    <itemref idref=\"cover\"/>");
            }

            var encTitle = WebUtility.HtmlEncode(book.Title);
            var encSub = WebUtility.HtmlEncode(book.Compile.Subtitle);
            var encAuthor = WebUtility.HtmlEncode(book.Compile.AuthorName);
            var encDed = WebUtility.HtmlEncode(book.Compile.Dedication);
            var encEpi = WebUtility.HtmlEncode(book.Compile.Epigraph);
            var encIsbn = WebUtility.HtmlEncode(book.Compile.Isbn);
            var encPub = WebUtility.HtmlEncode(book.Compile.Publisher);
            var encYear = WebUtility.HtmlEncode(book.Compile.CopyrightYear);

            AddEntry("OEBPS/title.xhtml", $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <!DOCTYPE html>
                <html xmlns="http://www.w3.org/1999/xhtml" xml:lang="{lang}">
                <head><title>{encTitle}</title><link rel="stylesheet" href="style.css" type="text/css"/></head>
                <body>
                  <h1 class="book-title">{encTitle}</h1>
                  {(string.IsNullOrWhiteSpace(encSub) ? "" : $"<p class=\"subtitle\">{encSub}</p>")}
                  <p class="author">{encAuthor}</p>
                  <p class="copyright">Copyright © {encYear} by {encAuthor}. All rights reserved.{(string.IsNullOrWhiteSpace(encPub) ? "" : $" Published by {encPub}.")}{(string.IsNullOrWhiteSpace(encIsbn) ? "" : $" ISBN {encIsbn}.")}</p>
                  {(string.IsNullOrWhiteSpace(encDed) ? "" : $"<p class=\"dedication\">{encDed}</p>")}
                  {(string.IsNullOrWhiteSpace(encEpi) ? "" : $"<p class=\"epigraph\">{encEpi}</p>")}
                </body></html>
                """);

            manifestItems.AppendLine("    <item id=\"title\" href=\"title.xhtml\" media-type=\"application/xhtml+xml\"/>");
            spineItems.AppendLine("    <itemref idref=\"title\"/>");
            if (book.Compile.IncludeToc)
                spineItems.AppendLine("    <itemref idref=\"nav\"/>");

            for (var i = 0; i < chapters.Count; i++)
            {
                var ch = chapters[i];
                var id = $"ch{i + 1:D2}";
                var href = $"{id}.xhtml";
                var chTitleEnc = WebUtility.HtmlEncode(ch.Title);

                var bodySb = new StringBuilder();
                bodySb.AppendLine(CultureInfo.InvariantCulture, $"  <h1 class=\"chapter\">{chTitleEnc}</h1>");
                for (var s = 0; s < ch.SceneContents.Count; s++)
                {
                    if (s > 0)
                        bodySb.AppendLine(CultureInfo.InvariantCulture, $"  <p class=\"ornament\">{WebUtility.HtmlEncode(book.Compile.SceneBreakOrnament)}</p>");
                    var paras = ch.SceneContents[s].Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
                    for (var p = 0; p < paras.Length; p++)
                    {
                        var trimmed = paras[p].Trim();
                        if (trimmed.StartsWith("## ", StringComparison.Ordinal))
                        {
                            bodySb.AppendLine(CultureInfo.InvariantCulture, $"  <h2 class=\"subhead\">{FormatInlineXhtml(trimmed[3..].Trim())}</h2>");
                        }
                        else if (trimmed.StartsWith("> ", StringComparison.Ordinal))
                        {
                            bodySb.AppendLine(CultureInfo.InvariantCulture, $"  <blockquote><p class=\"first\">{FormatInlineXhtml(trimmed[2..].Trim())}</p></blockquote>");
                        }
                        else
                        {
                            var cls = p == 0 ? " class=\"first\"" : "";
                            bodySb.AppendLine(CultureInfo.InvariantCulture, $"  <p{cls}>{FormatInlineXhtml(trimmed)}</p>");
                        }
                    }
                }

                AddEntry($"OEBPS/{href}", $"""
                    <?xml version="1.0" encoding="UTF-8"?>
                    <!DOCTYPE html>
                    <html xmlns="http://www.w3.org/1999/xhtml" xml:lang="{lang}">
                    <head><title>{chTitleEnc}</title><link rel="stylesheet" href="style.css" type="text/css"/></head>
                    <body>
                    {bodySb}
                    </body></html>
                    """);

                manifestItems.AppendLine(CultureInfo.InvariantCulture, $"    <item id=\"{id}\" href=\"{href}\" media-type=\"application/xhtml+xml\"/>");
                spineItems.AppendLine(CultureInfo.InvariantCulture, $"    <itemref idref=\"{id}\"/>");
                navItems.AppendLine(CultureInfo.InvariantCulture, $"      <li><a href=\"{href}\">{chTitleEnc}</a></li>");
                ncxPoints.AppendLine(CultureInfo.InvariantCulture, $"    <navPoint id=\"nav{playOrder}\" playOrder=\"{playOrder}\"><navLabel><text>{chTitleEnc}</text></navLabel><content src=\"{href}\"/></navPoint>");
                playOrder++;
            }

            // Optional Back Matter: Acknowledgements & About the Author
            if (!string.IsNullOrWhiteSpace(book.Compile.Acknowledgements))
            {
                AddEntry("OEBPS/acknowledgements.xhtml", $"""
                    <?xml version="1.0" encoding="UTF-8"?>
                    <!DOCTYPE html>
                    <html xmlns="http://www.w3.org/1999/xhtml" xml:lang="{lang}">
                    <head><title>Acknowledgements</title><link rel="stylesheet" href="style.css" type="text/css"/></head>
                    <body><h1 class="chapter">Acknowledgements</h1><p class="first">{WebUtility.HtmlEncode(book.Compile.Acknowledgements.Trim())}</p></body></html>
                    """);
                manifestItems.AppendLine("    <item id=\"ack\" href=\"acknowledgements.xhtml\" media-type=\"application/xhtml+xml\"/>");
                spineItems.AppendLine("    <itemref idref=\"ack\"/>");
                navItems.AppendLine("      <li><a href=\"acknowledgements.xhtml\">Acknowledgements</a></li>");
                ncxPoints.AppendLine(CultureInfo.InvariantCulture, $"    <navPoint id=\"nav{playOrder}\" playOrder=\"{playOrder}\"><navLabel><text>Acknowledgements</text></navLabel><content src=\"acknowledgements.xhtml\"/></navPoint>");
                playOrder++;
            }

            if (!string.IsNullOrWhiteSpace(book.Compile.AboutAuthor))
            {
                AddEntry("OEBPS/about.xhtml", $"""
                    <?xml version="1.0" encoding="UTF-8"?>
                    <!DOCTYPE html>
                    <html xmlns="http://www.w3.org/1999/xhtml" xml:lang="{lang}">
                    <head><title>About the Author</title><link rel="stylesheet" href="style.css" type="text/css"/></head>
                    <body><h1 class="chapter">About the Author</h1><p class="first">{WebUtility.HtmlEncode(book.Compile.AboutAuthor.Trim())}</p></body></html>
                    """);
                manifestItems.AppendLine("    <item id=\"about\" href=\"about.xhtml\" media-type=\"application/xhtml+xml\"/>");
                spineItems.AppendLine("    <itemref idref=\"about\"/>");
                navItems.AppendLine("      <li><a href=\"about.xhtml\">About the Author</a></li>");
                ncxPoints.AppendLine(CultureInfo.InvariantCulture, $"    <navPoint id=\"nav{playOrder}\" playOrder=\"{playOrder}\"><navLabel><text>About the Author</text></navLabel><content src=\"about.xhtml\"/></navPoint>");
            }

            // 6. nav.xhtml & toc.ncx
            AddEntry("OEBPS/nav.xhtml", $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <!DOCTYPE html>
                <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops" xml:lang="{lang}">
                <head><title>Table of Contents</title><link rel="stylesheet" href="style.css" type="text/css"/></head>
                <body><nav epub:type="toc" id="toc"><h1>Contents</h1><ol>
                {navItems}    </ol></nav></body></html>
                """);

            AddEntry("OEBPS/toc.ncx", $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <ncx xmlns="http://www.daisy.org/z3986/2005/ncx/" version="2005-1">
                  <head><meta name="dtb:uid" content="{uid}"/></head>
                  <docTitle><text>{encTitle}</text></docTitle>
                  <navMap>
                {ncxPoints}  </navMap>
                </ncx>
                """);

            // 7. content.opf
            AddEntry("OEBPS/content.opf", $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="pub-id">
                  <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                    <dc:identifier id="pub-id">{uid}</dc:identifier>
                    <dc:title>{encTitle}</dc:title>
                    <dc:creator>{encAuthor}</dc:creator>
                    <dc:language>{lang}</dc:language>
                    <dc:publisher>{WebUtility.HtmlEncode(book.Compile.Publisher)}</dc:publisher>
                    <meta property="dcterms:modified">{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}</meta>
                  </metadata>
                  <manifest>
                {manifestItems}  </manifest>
                  <spine toc="ncx">
                {spineItems}  </spine>
                </package>
                """);
        }

        File.Move(tmp, full, overwrite: true);
    }

    /// <summary>
    /// Compiles the book into a KDP / IngramSpark Print-Ready Trade Paperback PDF with mirrored
    /// inside gutter margins, ornamental chapter headers, drop caps, and running verso/recto headers.
    /// </summary>
    public static void CompileToPrintPdf(BookProject book, string destinationPath)
    {
        BookPdfFontResolver.EnsureRegistered();
        var (pageW, pageH) = book.Compile.TrimSize switch
        {
            "5x8" => (360.0, 576.0),
            "5.5x8.5" => (396.0, 612.0),
            "A5" => (420.0, 595.0),
            "A4" => (595.0, 842.0),
            _ => (432.0, 648.0) // 6" x 9" standard trade paperback
        };

        var chapters = GroupIntoChapters(book);
        var full = Path.GetFullPath(destinationPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full) ?? ".");
        var tmp = full + ".folio.tmp";

        using var doc = new PdfDocument();
        doc.Info.Title = book.Title;
        doc.Info.Author = book.Compile.AuthorName;
        doc.Info.Creator = "Folio Writer · Author Studio";

        var bodyFamily = book.Compile.BodyFont switch
        {
            "Inter" or "Segoe UI" or "Sans" => "FolioSans",
            _ => book.Compile.ThemeName == "Modern Thriller" ? "FolioSans" : "FolioSerif"
        };
        var bodySizePt = Math.Clamp(book.Compile.BodyFontSizePt, 8.5, 16.0);
        var lineSpacing = Math.Clamp(book.Compile.LineSpacing, 1.1, 2.2);
        var titleFont = new XFont(bodyFamily, 24, XFontStyleEx.Bold);
        var subFont = new XFont(bodyFamily, 12, XFontStyleEx.Italic);
        var chapFont = new XFont(bodyFamily, 16, XFontStyleEx.Bold);
        var subheadFont = new XFont(bodyFamily, bodySizePt + 2.0, XFontStyleEx.Bold);
        var bodyFont = new XFont(bodyFamily, bodySizePt, XFontStyleEx.Regular);
        var bodyBoldFont = new XFont(bodyFamily, bodySizePt, XFontStyleEx.Bold);
        var bodyItalicFont = new XFont(bodyFamily, bodySizePt, XFontStyleEx.Italic);
        var bodyBoldItalicFont = new XFont(bodyFamily, bodySizePt, XFontStyleEx.BoldItalic);
        var dropCapFont = new XFont(bodyFamily, Math.Round(bodySizePt * 2.75, 1), XFontStyleEx.Bold);
        var metaFont = new XFont(bodyFamily, 8.5, XFontStyleEx.Regular);
        var darkBrush = new XSolidBrush(XColor.FromArgb(24, 24, 27));
        var mutedBrush = new XSolidBrush(XColor.FromArgb(100, 116, 139));

        var insideGutter = Math.Clamp(book.Compile.InsideGutterPt, 28.0, 96.0);
        var outsideMargin = Math.Clamp(book.Compile.OutsideMarginPt, 24.0, 84.0);
        const double topMargin = 54.0;
        const double bottomMargin = 52.0;
        var textW = Math.Max(140.0, pageW - insideGutter - outsideMargin);
        var lineH = Math.Round(bodySizePt * lineSpacing, 1);
        var paraIndentPt = Math.Clamp(book.Compile.FirstLineIndentPt, 0.0, 42.0);

        // 0. Optional Cover Image Page
        if (!string.IsNullOrWhiteSpace(book.Compile.CoverImagePath) && File.Exists(book.Compile.CoverImagePath))
        {
            try
            {
                var covPage = doc.AddPage();
                covPage.Width = XUnit.FromPoint(pageW);
                covPage.Height = XUnit.FromPoint(pageH);
                using var cg = XGraphics.FromPdfPage(covPage);
                using var xImg = XImage.FromFile(book.Compile.CoverImagePath);
                cg.DrawImage(xImg, 0, 0, pageW, pageH);
            }
            catch { /* invalid cover image skipped */ }
        }

        // 1. Title Page (recto)
        var titlePage = doc.AddPage();
        titlePage.Width = XUnit.FromPoint(pageW);
        titlePage.Height = XUnit.FromPoint(pageH);
        using (var g = XGraphics.FromPdfPage(titlePage))
        {
            g.DrawString(book.Title, titleFont, darkBrush, new XRect(outsideMargin, pageH * 0.28, pageW - 2 * outsideMargin, 40), XStringFormats.Center);
            if (!string.IsNullOrWhiteSpace(book.Compile.Subtitle))
                g.DrawString(book.Compile.Subtitle, subFont, mutedBrush, new XRect(outsideMargin, pageH * 0.36, pageW - 2 * outsideMargin, 24), XStringFormats.Center);
            g.DrawString(book.Compile.AuthorName.ToUpperInvariant(), new XFont(bodyFamily, 11, XFontStyleEx.Regular), darkBrush, new XRect(outsideMargin, pageH * 0.56, pageW - 2 * outsideMargin, 24), XStringFormats.Center);
            g.DrawString(book.Compile.Publisher, metaFont, mutedBrush, new XRect(outsideMargin, pageH - 72, pageW - 2 * outsideMargin, 18), XStringFormats.Center);
        }

        // 2. Copyright, Dedication & Epigraph page (verso)
        var copyPage = doc.AddPage();
        copyPage.Width = XUnit.FromPoint(pageW);
        copyPage.Height = XUnit.FromPoint(pageH);
        using (var g = XGraphics.FromPdfPage(copyPage))
        {
            if (!string.IsNullOrWhiteSpace(book.Compile.Dedication))
                g.DrawString(book.Compile.Dedication, subFont, darkBrush, new XRect(outsideMargin, pageH * 0.26, pageW - 2 * outsideMargin, 48), XStringFormats.Center);
            if (!string.IsNullOrWhiteSpace(book.Compile.Epigraph))
                g.DrawString(book.Compile.Epigraph, subFont, mutedBrush, new XRect(outsideMargin + 18, pageH * 0.42, pageW - 2 * (outsideMargin + 18), 64), XStringFormats.Center);
            var copyrightLine = $"Copyright © {book.Compile.CopyrightYear} by {book.Compile.AuthorName}. All rights reserved.";
            g.DrawString(copyrightLine, metaFont, mutedBrush, new XRect(outsideMargin, pageH - 96, pageW - 2 * outsideMargin, 18), XStringFormats.Center);
            if (!string.IsNullOrWhiteSpace(book.Compile.Isbn))
                g.DrawString($"ISBN {book.Compile.Isbn}", metaFont, mutedBrush, new XRect(outsideMargin, pageH - 78, pageW - 2 * outsideMargin, 18), XStringFormats.Center);
        }

        // 3. Optional Table of Contents page
        PdfPage? tocPage = null;
        if (book.Compile.IncludeToc)
        {
            tocPage = doc.AddPage();
            tocPage.Width = XUnit.FromPoint(pageW);
            tocPage.Height = XUnit.FromPoint(pageH);
        }

        var frontMatterPageCount = doc.PageCount;
        var chapterStartBookPages = new List<(string Title, int BookPage)>();

        // Append Acknowledgements / About the Author as trailing print sections if present
        var printSections = new List<CompiledChapter>(chapters);
        if (!string.IsNullOrWhiteSpace(book.Compile.Acknowledgements))
            printSections.Add(new CompiledChapter("Acknowledgements", [book.Compile.Acknowledgements.Trim()]));
        if (!string.IsNullOrWhiteSpace(book.Compile.AboutAuthor))
            printSections.Add(new CompiledChapter("About the Author", [book.Compile.AboutAuthor.Trim()]));

        // Track chapter header metadata for running headers
        var pageChapterTitle = new Dictionary<int, (string Chapter, bool IsOpener)>();

        foreach (var ch in printSections)
        {
            var page = doc.AddPage();
            page.Width = XUnit.FromPoint(pageW);
            page.Height = XUnit.FromPoint(pageH);
            var pageIdx = doc.PageCount - 1;
            pageChapterTitle[pageIdx] = (ch.Title, true);
            chapterStartBookPages.Add((ch.Title, (pageIdx - frontMatterPageCount) + 1));
            var g = XGraphics.FromPdfPage(page);

            double OriginX(int pIndex) => (pIndex % 2 == 0) ? insideGutter : outsideMargin;
            var y = topMargin + 44;

            try
            {
                // Chapter opener heading
                g.DrawString(ch.Title, chapFont, darkBrush, new XRect(OriginX(pageIdx), y, textW, 30), XStringFormats.Center);
                y += 38;
                g.DrawLine(new XPen(XColor.FromArgb(148, 163, 184), 0.6), OriginX(pageIdx) + textW * 0.35, y, OriginX(pageIdx) + textW * 0.65, y);
                y += 24;

                void NewPage()
                {
                    g.Dispose();
                    page = doc.AddPage();
                    page.Width = XUnit.FromPoint(pageW);
                    page.Height = XUnit.FromPoint(pageH);
                    pageIdx = doc.PageCount - 1;
                    pageChapterTitle[pageIdx] = (ch.Title, false);
                    g = XGraphics.FromPdfPage(page);
                    y = topMargin;
                }

                for (var s = 0; s < ch.SceneContents.Count; s++)
                {
                    if (s > 0)
                    {
                        if (y + 32 > pageH - bottomMargin) NewPage();
                        y += 10;
                        g.DrawString(book.Compile.SceneBreakOrnament, metaFont, mutedBrush, new XRect(OriginX(pageIdx), y, textW, 16), XStringFormats.Center);
                        y += 22;
                    }

                    var paras = ch.SceneContents[s].Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
                    for (var p = 0; p < paras.Length; p++)
                    {
                        var para = paras[p].Trim();
                        if (string.IsNullOrEmpty(para)) continue;
                        if (para.StartsWith("## ", StringComparison.Ordinal))
                        {
                            if (y + lineH * 2 > pageH - bottomMargin) NewPage();
                            y += 6;
                            g.DrawString(para[3..].Trim(), subheadFont, darkBrush, new XPoint(OriginX(pageIdx), y), XStringFormats.TopLeft);
                            y += lineH + 6;
                            continue;
                        }
                        var isQuote = para.StartsWith("> ", StringComparison.Ordinal);
                        if (isQuote) para = para[2..].Trim();
                        var isFirst = p == 0;
                        var useDrop = isFirst && !isQuote && s == 0 && book.Compile.UseDropCaps && para.Length > 2 && char.IsLetter(para[0]);
                        var firstIndent = isQuote ? 20.0 : (isFirst ? 0.0 : paraIndentPt);

                        if (useDrop)
                        {
                            if (y + lineH * 2.5 > pageH - bottomMargin) NewPage();
                            var letter = para[..1].ToUpperInvariant();
                            var dcW = g.MeasureString(letter, dropCapFont).Width + 5;
                            g.DrawString(letter, dropCapFont, darkBrush, new XPoint(OriginX(pageIdx), y - 4), XStringFormats.TopLeft);
                            para = para[1..];
                            firstIndent = dcW;
                        }

                        var styledWords = TokenizeInlineRuns(para, defaultItalic: isQuote);
                        var lineWords = new List<(string Text, XFont Font, bool Underline)>();
                        double curLineW = 0;
                        var spaceW = g.MeasureString(" ", bodyFont).Width;
                        var lineNum = 0;

                        XFont PickFont(bool b, bool it) => (b, it) switch
                        {
                            (true, true) => bodyBoldItalicFont,
                            (true, false) => bodyBoldFont,
                            (false, true) => bodyItalicFont,
                            _ => bodyFont
                        };

                        void FlushLine(bool endOfPara)
                        {
                            if (lineWords.Count == 0) return;
                            var indent = isQuote ? 20.0 : (useDrop ? (lineNum < 2 ? firstIndent : 0.0) : (lineNum == 0 ? firstIndent : 0.0));
                            if (y + lineH > pageH - bottomMargin) NewPage();
                            var x = OriginX(pageIdx) + indent;
                            for (var wi = 0; wi < lineWords.Count; wi++)
                            {
                                var (wt, wf, wu) = lineWords[wi];
                                g.DrawString(wt, wf, isQuote ? mutedBrush : darkBrush, new XPoint(x, y), XStringFormats.TopLeft);
                                var wWidth = g.MeasureString(wt, wf).Width;
                                if (wu)
                                    g.DrawLine(new XPen(XColor.FromArgb(40, 40, 46), 0.6), x, y + bodySizePt + 1, x + wWidth, y + bodySizePt + 1);
                                x += wWidth + spaceW;
                            }
                            y += endOfPara ? lineH + 2.5 : lineH;
                            lineNum++;
                            lineWords.Clear();
                            curLineW = 0;
                        }

                        foreach (var (word, isB, isI, isU) in styledWords)
                        {
                            var wf = PickFont(isB, isI);
                            var ww = g.MeasureString(word, wf).Width;
                            var indent = isQuote ? 20.0 : (useDrop ? (lineNum < 2 ? firstIndent : 0.0) : (lineNum == 0 ? firstIndent : 0.0));
                            var avail = Math.Max(60, textW - indent - (isQuote ? 16 : 0));
                            var needed = lineWords.Count == 0 ? ww : curLineW + spaceW + ww;
                            if (needed > avail && lineWords.Count > 0)
                                FlushLine(false);
                            lineWords.Add((word, wf, isU));
                            curLineW = lineWords.Count == 1 ? ww : curLineW + spaceW + ww;
                        }
                        FlushLine(true);
                        if (useDrop && lineNum < 2)
                            y += lineH * (2 - lineNum);
                    }
                }
            }
            finally
            {
                g.Dispose();
            }
        }

        // Populate Table of Contents page now that chapter book page numbers are known
        if (tocPage is not null)
        {
            using var tg = XGraphics.FromPdfPage(tocPage);
            var tocY = topMargin + 20;
            tg.DrawString("Contents", chapFont, darkBrush, new XRect(insideGutter, tocY, textW, 28), XStringFormats.Center);
            tocY += 42;
            foreach (var (chTitle, pg) in chapterStartBookPages)
            {
                if (tocY + 18 > pageH - bottomMargin) break;
                tg.DrawString(chTitle, bodyFont, darkBrush, new XRect(insideGutter, tocY, textW - 36, 16), XStringFormats.CenterLeft);
                tg.DrawString(pg.ToString(CultureInfo.InvariantCulture), bodyFont, mutedBrush, new XRect(insideGutter, tocY, textW, 16), XStringFormats.CenterRight);
                tocY += 20;
            }
        }

        // Add running verso/recto headers & centered folio page numbers
        var bookPageNum = 1;
        for (var i = frontMatterPageCount; i < doc.PageCount; i++)
        {
            using var fg = XGraphics.FromPdfPage(doc.Pages[i], XGraphicsPdfPageOptions.Append);
            var ox = (i % 2 == 0) ? insideGutter : outsideMargin;
            var isOpener = pageChapterTitle.TryGetValue(i, out var meta) && meta.IsOpener;
            if (!isOpener)
            {
                var hdrText = (i % 2 == 0) ? (meta.Chapter ?? book.Title) : book.Title;
                fg.DrawString(hdrText.ToUpperInvariant(), metaFont, mutedBrush, new XRect(ox, 24, textW, 14), XStringFormats.Center);
            }
            fg.DrawString(bookPageNum.ToString(CultureInfo.InvariantCulture), metaFont, mutedBrush, new XRect(ox, pageH - 34, textW, 14), XStringFormats.Center);
            bookPageNum++;
        }

        doc.Save(tmp);
        File.Move(tmp, full, overwrite: true);
    }

    /// <summary>
    /// Compiles the manuscript into a clean Markdown (.md) book document.
    /// </summary>
    public static void CompileToMarkdown(BookProject book, string destinationPath)
    {
        var full = Path.GetFullPath(destinationPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full) ?? ".");
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"# {book.Title}");
        if (!string.IsNullOrWhiteSpace(book.Compile.Subtitle))
            sb.AppendLine(CultureInfo.InvariantCulture, $"*{book.Compile.Subtitle}*");
        sb.AppendLine(CultureInfo.InvariantCulture, $"\nBy **{book.Compile.AuthorName}**\n");
        if (!string.IsNullOrWhiteSpace(book.Compile.Dedication))
            sb.AppendLine(CultureInfo.InvariantCulture, $"> *{book.Compile.Dedication}*\n");
        foreach (var ch in GroupIntoChapters(book))
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"## {ch.Title}\n");
            for (var s = 0; s < ch.SceneContents.Count; s++)
            {
                if (s > 0) sb.AppendLine("\n---\n");
                sb.AppendLine(ch.SceneContents[s].Trim());
                sb.AppendLine();
            }
        }
        if (!string.IsNullOrWhiteSpace(book.Compile.Acknowledgements))
            sb.AppendLine(CultureInfo.InvariantCulture, $"## Acknowledgements\n\n{book.Compile.Acknowledgements.Trim()}\n");
        if (!string.IsNullOrWhiteSpace(book.Compile.AboutAuthor))
            sb.AppendLine(CultureInfo.InvariantCulture, $"## About the Author\n\n{book.Compile.AboutAuthor.Trim()}\n");
        File.WriteAllText(full, sb.ToString(), new UTF8Encoding(false));
    }

    /// <summary>
    /// Compiles the manuscript into a clean Plain Text (.txt) manuscript file.
    /// </summary>
    public static void CompileToPlainText(BookProject book, string destinationPath)
    {
        var full = Path.GetFullPath(destinationPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full) ?? ".");
        var sb = new StringBuilder();
        sb.AppendLine(book.Title.ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(book.Compile.Subtitle))
            sb.AppendLine(book.Compile.Subtitle);
        sb.AppendLine(CultureInfo.InvariantCulture, $"by {book.Compile.AuthorName}");
        sb.AppendLine(new string('=', 60));
        sb.AppendLine();
        foreach (var ch in GroupIntoChapters(book))
        {
            sb.AppendLine(ch.Title.ToUpperInvariant());
            sb.AppendLine(new string('-', Math.Min(48, ch.Title.Length)));
            sb.AppendLine();
            for (var s = 0; s < ch.SceneContents.Count; s++)
            {
                if (s > 0) sb.AppendLine(CultureInfo.InvariantCulture, $"\n    {book.Compile.SceneBreakOrnament}\n");
                sb.AppendLine(ch.SceneContents[s].Trim());
                sb.AppendLine();
            }
            sb.AppendLine();
        }
        File.WriteAllText(full, sb.ToString(), new UTF8Encoding(false));
    }

    /// <summary>
    /// Compiles the manuscript into Standard Literary Agent Submission Format (Shunn Format .docx):
    /// 12pt Courier New, double-spaced, 1-inch margins, rounded word count on Title Page, # scene breaks.
    /// </summary>
    public static void CompileToShunnDocx(BookProject book, string destinationPath)
    {
        var full = Path.GetFullPath(destinationPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full) ?? ".");
        var tmp = full + ".folio.tmp";
        var chapters = GroupIntoChapters(book);
        var roundedWords = ((book.TotalManuscriptWords + 50) / 100) * 100;
        var lastName = (book.Compile.AuthorName ?? "Author").Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "Author";

        using (var doc = WordprocessingDocument.Create(tmp, WordprocessingDocumentType.Document))
        {
            doc.PackageProperties.Title = book.Title;
            doc.PackageProperties.Creator = book.Compile.AuthorName;
            var main = doc.AddMainDocumentPart();
            var body = new Body();

            Paragraph MakeShunnPara(string text, JustificationValues align, bool firstLineIndent = false, bool bold = false)
            {
                var pPr = new ParagraphProperties(
                    new SpacingBetweenLines { Line = "480", LineRule = LineSpacingRuleValues.Auto, After = "0", Before = "0" },
                    new Justification { Val = align });
                if (firstLineIndent) pPr.AppendChild(new Indentation { FirstLine = "720" }); // 0.5 inch
                var rPr = new RunProperties(
                    new RunFonts { Ascii = "Courier New", HighAnsi = "Courier New" },
                    new FontSize { Val = "24" }); // 12pt
                if (bold) rPr.AppendChild(new Bold());
                return new Paragraph(pPr, new Run(rPr, new Text(text) { Space = SpaceProcessingModeValues.Preserve }));
            }

            // Shunn Title Page
            body.AppendChild(MakeShunnPara($"{book.Compile.AuthorName}   |   Approx. {roundedWords:N0} words", JustificationValues.Left));
            body.AppendChild(MakeShunnPara("", JustificationValues.Center));
            body.AppendChild(MakeShunnPara("", JustificationValues.Center));
            body.AppendChild(MakeShunnPara(book.Title.ToUpperInvariant(), JustificationValues.Center, bold: true));
            body.AppendChild(MakeShunnPara($"by {book.Compile.AuthorName}", JustificationValues.Center));
            body.AppendChild(new Paragraph(new Run(new Break { Type = BreakValues.Page })));

            // Chapters
            for (var c = 0; c < chapters.Count; c++)
            {
                if (c > 0) body.AppendChild(new Paragraph(new Run(new Break { Type = BreakValues.Page })));
                body.AppendChild(MakeShunnPara(chapters[c].Title.ToUpperInvariant(), JustificationValues.Center, bold: true));
                body.AppendChild(MakeShunnPara("", JustificationValues.Left));

                for (var s = 0; s < chapters[c].SceneContents.Count; s++)
                {
                    if (s > 0) body.AppendChild(MakeShunnPara("#", JustificationValues.Center));
                    var paras = chapters[c].SceneContents[s].Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
                    foreach (var p in paras)
                        body.AppendChild(MakeShunnPara(p.Trim(), JustificationValues.Left, firstLineIndent: true));
                }
            }

            body.AppendChild(MakeShunnPara("###", JustificationValues.Center));

            // Running header: LASTNAME / TITLE
            var hdrPart = main.AddNewPart<HeaderPart>();
            hdrPart.Header = new Header(MakeShunnPara($"{lastName.ToUpperInvariant()} / {book.Title.ToUpperInvariant()}", JustificationValues.Right));
            hdrPart.Header.Save();

            var sectPr = new SectionProperties(
                new HeaderReference { Type = HeaderFooterValues.Default, Id = main.GetIdOfPart(hdrPart) },
                new TitlePage(),
                new PageSize { Width = 12240, Height = 15840 }, // US Letter
                new PageMargin { Top = 1440, Bottom = 1440, Left = 1440, Right = 1440 }); // 1 inch all around
            body.AppendChild(sectPr);
            main.Document = new Document(body);
            main.Document.Save();
        }

        File.Move(tmp, full, overwrite: true);
    }

    public static string FormatInlineXhtml(string text)
    {
        var sb = new StringBuilder(text.Length + 32);
        var i = 0;
        while (i < text.Length)
        {
            if (i + 3 < text.Length && text[i] == '*' && text[i + 1] == '*')
            {
                var close = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (close > i + 2)
                {
                    sb.Append("<strong>").Append(WebUtility.HtmlEncode(text[(i + 2)..close])).Append("</strong>");
                    i = close + 2;
                    continue;
                }
            }
            if (i + 3 < text.Length && text[i] == '_' && text[i + 1] == '_')
            {
                var close = text.IndexOf("__", i + 2, StringComparison.Ordinal);
                if (close > i + 2)
                {
                    sb.Append("<u>").Append(WebUtility.HtmlEncode(text[(i + 2)..close])).Append("</u>");
                    i = close + 2;
                    continue;
                }
            }
            if (i + 2 < text.Length && text[i] == '*')
            {
                var close = text.IndexOf('*', i + 1);
                if (close > i + 1)
                {
                    sb.Append("<em>").Append(WebUtility.HtmlEncode(text[(i + 1)..close])).Append("</em>");
                    i = close + 1;
                    continue;
                }
            }
            sb.Append(WebUtility.HtmlEncode(text[i].ToString()));
            i++;
        }
        return sb.ToString();
    }

    private static List<(string Word, bool Bold, bool Italic, bool Underline)> TokenizeInlineRuns(string para, bool defaultItalic = false)
    {
        var result = new List<(string, bool, bool, bool)>();
        var i = 0;
        void EmitSpan(string span, bool b, bool it, bool u)
        {
            foreach (var w in span.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                result.Add((w, b, it || defaultItalic, u));
        }

        var plainStart = 0;
        while (i < para.Length)
        {
            if (i + 3 < para.Length && para[i] == '*' && para[i + 1] == '*')
            {
                var close = para.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (close > i + 2)
                {
                    if (i > plainStart) EmitSpan(para[plainStart..i], false, false, false);
                    EmitSpan(para[(i + 2)..close], true, false, false);
                    i = close + 2;
                    plainStart = i;
                    continue;
                }
            }
            if (i + 3 < para.Length && para[i] == '_' && para[i + 1] == '_')
            {
                var close = para.IndexOf("__", i + 2, StringComparison.Ordinal);
                if (close > i + 2)
                {
                    if (i > plainStart) EmitSpan(para[plainStart..i], false, false, false);
                    EmitSpan(para[(i + 2)..close], false, false, true);
                    i = close + 2;
                    plainStart = i;
                    continue;
                }
            }
            if (i + 2 < para.Length && para[i] == '*')
            {
                var close = para.IndexOf('*', i + 1);
                if (close > i + 1)
                {
                    if (i > plainStart) EmitSpan(para[plainStart..i], false, false, false);
                    EmitSpan(para[(i + 1)..close], false, true, false);
                    i = close + 1;
                    plainStart = i;
                    continue;
                }
            }
            i++;
        }
        if (plainStart < para.Length)
            EmitSpan(para[plainStart..], false, false, false);
        return result;
    }

    private sealed class BookPdfFontResolver : IFontResolver
    {
        public static void EnsureRegistered()
        {
            lock (SystemFontLocator.GlobalResolverLock)
                GlobalFontSettings.FontResolver ??= new BookPdfFontResolver();
        }

        public FontResolverInfo? ResolveTypeface(string familyName, bool isBold, bool isItalic)
        {
            var (faceKey, simBold, simItalic) = SystemFontLocator.ResolveTypeface(familyName, isBold, isItalic);
            return new FontResolverInfo(faceKey, mustSimulateBold: simBold, mustSimulateItalic: simItalic);
        }

        public byte[]? GetFont(string faceName) => SystemFontLocator.GetFontBytes(faceName);
    }
}
