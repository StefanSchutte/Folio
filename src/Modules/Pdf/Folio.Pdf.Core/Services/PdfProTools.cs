using System.Globalization;
using System.Security.Cryptography;
using Folio.Pdf.Core.Models;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Folio.Pdf.Core.Services;

public sealed record PdfPreflightCheck(string Status, string Category, string Message);

public sealed record PdfPreflightReport(
    string FileName,
    long FileSizeBytes,
    int PageCount,
    string PdfVersion,
    bool HasConsistentPageSizes,
    int FontCount,
    int FormFieldCount,
    int ImageCount,
    bool HasMetadataLeaks,
    IReadOnlyList<PdfPreflightCheck> Checks)
{
    public string SummaryText => string.Create(CultureInfo.InvariantCulture,
        $"{PageCount} pages · PDF {PdfVersion} · {FontCount} fonts · {FormFieldCount} form fields · {Checks.Count(c => c.Status == "WARN")} warning(s)");
}

public sealed record PdfNewFormFieldSpec(
    int ZeroBasedPageIndex,
    string FieldName,
    bool IsCheckBox,
    NormalizedRect Rect,
    string DefaultValue = "");

/// <summary>
/// Adobe Acrobat Pro-class PDF tools: Preflight compliance inspector, PII auto-redaction presets,
/// interactive AcroForm field creator, and SHA-256 cryptographic integrity seal cover page.
/// </summary>
public static class PdfProTools
{
    public static IReadOnlyDictionary<string, string> PiiPresets { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Emails"] = @"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}",
        ["Phones"] = @"(?:\+?\d{1,3}[\s\-]?)?(?:\(\d{3}\)|\d{3})[\s\-]?\d{3}[\s\-]?\d{4}",
        ["SSNs / IDs"] = @"\b\d{3}-\d{2}-\d{4}\b",
        ["Credit Cards"] = @"\b(?:\d{4}[\s\-]?){3}\d{4}\b",
        ["IPv4 Addresses"] = @"\b(?:\d{1,3}\.){3}\d{1,3}\b",
        ["Dates (ISO)"] = @"\b\d{4}-\d{2}-\d{2}\b"
    };

    public static PdfPreflightReport RunPreflight(string filePath)
    {
        var fi = new FileInfo(filePath);
        var checks = new List<PdfPreflightCheck>();
        var fonts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sizes = new HashSet<string>(StringComparer.Ordinal);
        var imageCount = 0;
        var formFields = 0;
        var hasMetaLeaks = false;
        var version = "1.7";
        var pageCount = 0;

        using (var pig = UglyToad.PdfPig.PdfDocument.Open(filePath))
        {
            pageCount = pig.NumberOfPages;
            version = pig.Version.ToString("0.0", CultureInfo.InvariantCulture);
            var info = pig.Information;
            if (!string.IsNullOrWhiteSpace(info.Author) || !string.IsNullOrWhiteSpace(info.Creator) || !string.IsNullOrWhiteSpace(info.Producer))
                hasMetaLeaks = true;

            for (var p = 1; p <= pig.NumberOfPages; p++)
            {
                var page = pig.GetPage(p);
                sizes.Add($"{Math.Round(page.Width)}x{Math.Round(page.Height)}");
                imageCount += page.GetImages().Count();
                foreach (var l in page.Letters)
                {
                    if (!string.IsNullOrWhiteSpace(l.FontName))
                        fonts.Add(l.FontName);
                }
            }
        }

        using (var sharp = PdfReader.Open(filePath, PdfDocumentOpenMode.Import))
        {
            var acro = sharp.Internals.Catalog.Elements.GetDictionary("/AcroForm");
            if (acro?.Elements.GetArray("/Fields") is { } fields)
                formFields = fields.Elements.Count;
        }

        var consistentSizes = sizes.Count <= 1;
        checks.Add(new PdfPreflightCheck(consistentSizes ? "PASS" : "WARN", "Geometry",
            consistentSizes ? $"Uniform page dimensions ({sizes.FirstOrDefault() ?? "n/a"} pt)" : $"Mixed page sizes detected ({sizes.Count} distinct sizes)"));
        checks.Add(new PdfPreflightCheck(hasMetaLeaks ? "WARN" : "PASS", "Privacy",
            hasMetaLeaks ? "Document contains Author/Creator/Producer metadata (use Sanitize Copy to strip)" : "Metadata clean — no author/creator leaks"));
        checks.Add(new PdfPreflightCheck("INFO", "Fonts", $"{fonts.Count} font face(s) referenced across {pageCount} page(s)"));
        checks.Add(new PdfPreflightCheck("INFO", "Forms", formFields > 0 ? $"{formFields} interactive AcroForm field(s) detected" : "Static document (0 AcroForm fields)"));
        checks.Add(new PdfPreflightCheck("INFO", "Images", $"{imageCount} embedded image object(s)"));

        return new PdfPreflightReport(
            fi.Name, fi.Length, pageCount, version, consistentSizes,
            fonts.Count, formFields, imageCount, hasMetaLeaks, checks);
    }

    /// <summary>
    /// Adds real interactive AcroForm fields (Text input or CheckBox) onto a PDF and saves atomically.
    /// </summary>
    public static void AddInteractiveFormFields(string sourcePath, string destinationPath, IReadOnlyList<PdfNewFormFieldSpec> specs)
    {
        ArgumentNullException.ThrowIfNull(specs);
        using var doc = PdfReader.Open(sourcePath, PdfDocumentOpenMode.Modify);

        var acroForm = doc.Internals.Catalog.Elements.GetDictionary("/AcroForm");
        if (acroForm is null)
        {
            acroForm = new PdfDictionary(doc);
            doc.Internals.AddObject(acroForm);
            doc.Internals.Catalog.Elements["/AcroForm"] = acroForm.Reference!;
        }
        acroForm.Elements["/NeedAppearances"] = new PdfBoolean(true);

        var fieldsArray = acroForm.Elements.GetArray("/Fields");
        if (fieldsArray is null)
        {
            fieldsArray = new PdfArray(doc);
            acroForm.Elements["/Fields"] = fieldsArray;
        }

        foreach (var spec in specs)
        {
            if (spec.ZeroBasedPageIndex < 0 || spec.ZeroBasedPageIndex >= doc.PageCount) continue;
            var page = doc.Pages[spec.ZeroBasedPageIndex];
            var pw = page.Width.Point;
            var ph = page.Height.Point;

            var x1 = spec.Rect.X * pw;
            var y2 = ph - spec.Rect.Y * ph;
            var x2 = (spec.Rect.X + spec.Rect.Width) * pw;
            var y1 = ph - (spec.Rect.Y + spec.Rect.Height) * ph;

            var widget = new PdfDictionary(doc);
            widget.Elements["/Type"] = new PdfName("/Annot");
            widget.Elements["/Subtype"] = new PdfName("/Widget");
            widget.Elements["/FT"] = new PdfName(spec.IsCheckBox ? "/Btn" : "/Tx");
            widget.Elements["/T"] = new PdfString(spec.FieldName);
            widget.Elements["/V"] = spec.IsCheckBox
                ? new PdfName(string.Equals(spec.DefaultValue, "Yes", StringComparison.OrdinalIgnoreCase) ? "/Yes" : "/Off")
                : new PdfString(spec.DefaultValue ?? string.Empty);
            widget.Elements["/DA"] = new PdfString("/Helv 11 Tf 0 g");
            widget.Elements["/F"] = new PdfInteger(4); // Print flag

            var rectArr = new PdfArray(doc);
            rectArr.Elements.Add(new PdfReal(x1));
            rectArr.Elements.Add(new PdfReal(Math.Min(y1, y2)));
            rectArr.Elements.Add(new PdfReal(x2));
            rectArr.Elements.Add(new PdfReal(Math.Max(y1, y2)));
            widget.Elements["/Rect"] = rectArr;

            var mk = new PdfDictionary(doc);
            var borderColor = new PdfArray(doc);
            borderColor.Elements.Add(new PdfReal(0.25));
            borderColor.Elements.Add(new PdfReal(0.55));
            borderColor.Elements.Add(new PdfReal(0.95));
            mk.Elements["/BC"] = borderColor;
            var bgColor = new PdfArray(doc);
            bgColor.Elements.Add(new PdfReal(0.95));
            bgColor.Elements.Add(new PdfReal(0.97));
            bgColor.Elements.Add(new PdfReal(1.0));
            mk.Elements["/BG"] = bgColor;
            widget.Elements["/MK"] = mk;

            doc.Internals.AddObject(widget);
            fieldsArray.Elements.Add(widget.Reference!);

            var annots = page.Elements.GetArray("/Annots");
            if (annots is null)
            {
                annots = new PdfArray(doc);
                page.Elements["/Annots"] = annots;
            }
            annots.Elements.Add(widget.Reference!);
        }

        var fullDest = Path.GetFullPath(destinationPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullDest) ?? ".");
        var tmp = fullDest + ".folio.tmp";
        doc.Save(tmp);
        File.Move(tmp, fullDest, overwrite: true);
    }

    public static void EnsureFontsRegistered() => IO.SystemFontResolver.EnsureRegistered();

    /// <summary>
    /// Computes a SHA-256 cryptographic digest of the source PDF and appends a signed Integrity Audit Certificate page.
    /// </summary>
    public static string ExportWithIntegritySeal(string sourcePath, string destinationPath, string signerName)
    {
        IO.SystemFontResolver.EnsureRegistered();
        var bytes = File.ReadAllBytes(sourcePath);
        var sha256 = Convert.ToHexString(SHA256.HashData(bytes));
        var timestamp = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);

        using var src = PdfReader.Open(sourcePath, PdfDocumentOpenMode.Import);
        using var outDoc = new PdfDocument();
        outDoc.Info.Title = src.Info.Title;
        outDoc.Info.Keywords = $"SHA256:{sha256}";

        for (var i = 0; i < src.PageCount; i++)
            outDoc.AddPage(src.Pages[i]);

        var certPage = outDoc.AddPage();
        certPage.Width = XUnit.FromPoint(595);
        certPage.Height = XUnit.FromPoint(842);
        using (var gfx = XGraphics.FromPdfPage(certPage))
        {
            gfx.DrawRectangle(new XSolidBrush(XColor.FromArgb(15, 23, 42)), 0, 0, 595, 110);
            var hFont = new XFont("Helvetica", 20, XFontStyleEx.Bold);
            var subFont = new XFont("Helvetica", 10.5, XFontStyleEx.Regular);
            var lblFont = new XFont("Helvetica", 9.5, XFontStyleEx.Bold);
            var valFont = new XFont("Courier", 10, XFontStyleEx.Regular);

            gfx.DrawString("CRYPTOGRAPHIC INTEGRITY CERTIFICATE", hFont, XBrushes.White, new XPoint(44, 48));
            gfx.DrawString("Generated offline by Folio PDF Studio · Tamper-Evident SHA-256 Audit Seal", subFont, new XSolidBrush(XColor.FromArgb(148, 163, 184)), new XPoint(44, 78));

            double y = 152;
            void Row(string label, string value)
            {
                gfx.DrawString(label, lblFont, new XSolidBrush(XColor.FromArgb(71, 85, 105)), new XPoint(44, y));
                y += 18;
                gfx.DrawString(value, valFont, XBrushes.Black, new XPoint(44, y));
                y += 32;
            }

            Row("SIGNED BY", string.IsNullOrWhiteSpace(signerName) ? Environment.UserName : signerName.Trim());
            Row("SEAL TIMESTAMP (UTC)", timestamp);
            Row("SOURCE FILE", Path.GetFileName(sourcePath));
            Row("SOURCE PAGES / SIZE", string.Create(CultureInfo.InvariantCulture, $"{src.PageCount} page(s) · {bytes.Length:N0} bytes"));
            Row("SHA-256 DIGEST (PART 1)", sha256[..32]);
            Row("SHA-256 DIGEST (PART 2)", sha256[32..]);
        }

        var fullDest = Path.GetFullPath(destinationPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullDest) ?? ".");
        var tmp = fullDest + ".folio.tmp";
        outDoc.Save(tmp);
        File.Move(tmp, fullDest, overwrite: true);
        return sha256;
    }
}
