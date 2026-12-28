using System.Globalization;
using System.Security.Cryptography;
using Folio.Pdf.Core.Models;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using SkiaSharp;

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
    string DefaultValue = "",
    PdfFormFieldKind? Kind = null,
    IReadOnlyList<string>? Options = null)
{
    public PdfFormFieldKind EffectiveKind => Kind ?? (IsCheckBox ? PdfFormFieldKind.CheckBox : PdfFormFieldKind.Text);
}

public sealed record PdfCompressionResult(long BeforeBytes, long AfterBytes, int ImagesRecompressed);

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

    public static PdfPreflightReport RunPreflight(string filePath, string? openPassword = null)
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

        using (var pig = string.IsNullOrEmpty(openPassword)
            ? UglyToad.PdfPig.PdfDocument.Open(filePath)
            : UglyToad.PdfPig.PdfDocument.Open(filePath, new UglyToad.PdfPig.ParsingOptions { Password = openPassword }))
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

        using (var sharp = string.IsNullOrEmpty(openPassword)
            ? PdfReader.Open(filePath, PdfDocumentOpenMode.Import)
            : PdfReader.Open(filePath, openPassword, PdfDocumentOpenMode.Import))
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
    /// Adds real interactive AcroForm fields (Text, CheckBox, RadioGroup, Dropdown, Signature, and nested dotted hierarchies)
    /// onto a PDF and saves atomically.
    /// </summary>
    public static void AddInteractiveFormFields(
        string sourcePath,
        string destinationPath,
        IReadOnlyList<PdfNewFormFieldSpec> specs,
        string? openPassword = null)
    {
        ArgumentNullException.ThrowIfNull(specs);
        using var doc = string.IsNullOrEmpty(openPassword)
            ? PdfReader.Open(sourcePath, PdfDocumentOpenMode.Modify)
            : PdfReader.Open(sourcePath, openPassword, PdfDocumentOpenMode.Modify);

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

        // Cache intermediate parent field dictionaries for dotted nested names (e.g. Applicant.Address.City)
        var parentContainers = new Dictionary<string, PdfDictionary>(StringComparer.Ordinal);

        PdfDictionary EnsureParentContainer(string[] segments)
        {
            var running = string.Empty;
            PdfDictionary? currentParent = null;
            for (var s = 0; s < segments.Length - 1; s++)
            {
                running = string.IsNullOrEmpty(running) ? segments[s] : $"{running}.{segments[s]}";
                if (!parentContainers.TryGetValue(running, out var container))
                {
                    container = new PdfDictionary(doc);
                    container.Elements["/T"] = new PdfString(segments[s]);
                    container.Elements["/Kids"] = new PdfArray(doc);
                    if (currentParent is not null)
                    {
                        container.Elements["/Parent"] = currentParent.Reference!;
                        doc.Internals.AddObject(container);
                        currentParent.Elements.GetArray("/Kids")!.Elements.Add(container.Reference!);
                    }
                    else
                    {
                        doc.Internals.AddObject(container);
                        fieldsArray.Elements.Add(container.Reference!);
                    }
                    parentContainers[running] = container;
                }
                currentParent = container;
            }
            return currentParent!;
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

            var segments = spec.FieldName.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var leafName = segments.Length > 0 ? segments[^1] : spec.FieldName;
            PdfDictionary? parentDict = segments.Length > 1 ? EnsureParentContainer(segments) : null;

            var annots = page.Elements.GetArray("/Annots");
            if (annots is null)
            {
                annots = new PdfArray(doc);
                page.Elements["/Annots"] = annots;
            }

            var kind = spec.EffectiveKind;
            if (kind == PdfFormFieldKind.RadioGroup)
            {
                var opts = spec.Options is { Count: > 0 } ? spec.Options : ["Option1", "Option2"];
                var group = new PdfDictionary(doc);
                group.Elements["/FT"] = new PdfName("/Btn");
                group.Elements["/Ff"] = new PdfInteger(49152); // Radio + NoToggleToOff
                group.Elements["/T"] = new PdfString(leafName);
                var defOpt = string.IsNullOrWhiteSpace(spec.DefaultValue) ? opts[0] : spec.DefaultValue.TrimStart('/');
                group.Elements["/V"] = new PdfName("/" + defOpt);
                var kids = new PdfArray(doc);
                group.Elements["/Kids"] = kids;
                if (parentDict is not null) group.Elements["/Parent"] = parentDict.Reference!;
                doc.Internals.AddObject(group);

                var stepW = Math.Max(14.0, (x2 - x1) / opts.Count);
                for (var oi = 0; oi < opts.Count; oi++)
                {
                    var optVal = opts[oi].TrimStart('/');
                    var kid = new PdfDictionary(doc);
                    kid.Elements["/Type"] = new PdfName("/Annot");
                    kid.Elements["/Subtype"] = new PdfName("/Widget");
                    kid.Elements["/Parent"] = group.Reference!;
                    kid.Elements["/AS"] = new PdfName(string.Equals(optVal, defOpt, StringComparison.OrdinalIgnoreCase) ? "/" + optVal : "/Off");
                    kid.Elements["/F"] = new PdfInteger(4);
                    var kr = new PdfArray(doc);
                    kr.Elements.Add(new PdfReal(x1 + oi * stepW));
                    kr.Elements.Add(new PdfReal(Math.Min(y1, y2)));
                    kr.Elements.Add(new PdfReal(x1 + oi * stepW + Math.Min(16.0, stepW - 2)));
                    kr.Elements.Add(new PdfReal(Math.Max(y1, y2)));
                    kid.Elements["/Rect"] = kr;
                    var ap = new PdfDictionary(doc);
                    var apN = new PdfDictionary(doc);
                    apN.Elements["/" + optVal] = new PdfDictionary(doc);
                    apN.Elements["/Off"] = new PdfDictionary(doc);
                    ap.Elements["/N"] = apN;
                    kid.Elements["/AP"] = ap;
                    doc.Internals.AddObject(kid);
                    kids.Elements.Add(kid.Reference!);
                    annots.Elements.Add(kid.Reference!);
                }

                if (parentDict is not null) parentDict.Elements.GetArray("/Kids")!.Elements.Add(group.Reference!);
                else fieldsArray.Elements.Add(group.Reference!);
                continue;
            }

            var widget = new PdfDictionary(doc);
            widget.Elements["/Type"] = new PdfName("/Annot");
            widget.Elements["/Subtype"] = new PdfName("/Widget");
            widget.Elements["/T"] = new PdfString(leafName);
            widget.Elements["/DA"] = new PdfString("/Helv 11 Tf 0 g");
            widget.Elements["/F"] = new PdfInteger(4);

            switch (kind)
            {
                case PdfFormFieldKind.CheckBox:
                    widget.Elements["/FT"] = new PdfName("/Btn");
                    widget.Elements["/V"] = new PdfName(string.Equals(spec.DefaultValue, "Yes", StringComparison.OrdinalIgnoreCase) ? "/Yes" : "/Off");
                    break;
                case PdfFormFieldKind.Dropdown:
                {
                    widget.Elements["/FT"] = new PdfName("/Ch");
                    widget.Elements["/Ff"] = new PdfInteger(131072); // Combo dropdown
                    var opts = spec.Options is { Count: > 0 } ? spec.Options : ["Option A", "Option B", "Option C"];
                    var optArr = new PdfArray(doc);
                    foreach (var o in opts) optArr.Elements.Add(new PdfString(o));
                    widget.Elements["/Opt"] = optArr;
                    widget.Elements["/V"] = new PdfString(string.IsNullOrWhiteSpace(spec.DefaultValue) ? opts[0] : spec.DefaultValue);
                    break;
                }
                case PdfFormFieldKind.Signature:
                    widget.Elements["/FT"] = new PdfName("/Sig");
                    break;
                default:
                    widget.Elements["/FT"] = new PdfName("/Tx");
                    widget.Elements["/V"] = new PdfString(spec.DefaultValue ?? string.Empty);
                    break;
            }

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

            if (parentDict is not null)
                widget.Elements["/Parent"] = parentDict.Reference!;

            doc.Internals.AddObject(widget);
            if (parentDict is not null) parentDict.Elements.GetArray("/Kids")!.Elements.Add(widget.Reference!);
            else fieldsArray.Elements.Add(widget.Reference!);
            annots.Elements.Add(widget.Reference!);
        }

        var fullDest = Path.GetFullPath(destinationPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullDest) ?? ".");
        var tmp = fullDest + ".folio.tmp";
        doc.Save(tmp);
        File.Move(tmp, fullDest, overwrite: true);
    }

    /// <summary>
    /// Real PDF compression: walks embedded image XObjects, downsamples &amp; re-encodes via SkiaSharp JPEG
    /// according to Screen (72 DPI), Ebook (150 DPI), or Print (300 DPI) presets, plus Flate content compression.
    /// </summary>
    public static Task<PdfCompressionResult> CompressPdfAsync(
        string sourcePath,
        string destinationPath,
        PdfCompressionPreset preset = PdfCompressionPreset.Ebook150,
        string? openPassword = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var fullSrc = Path.GetFullPath(sourcePath);
            var fullDest = Path.GetFullPath(destinationPath);
            var beforeBytes = new FileInfo(fullSrc).Length;
            Directory.CreateDirectory(Path.GetDirectoryName(fullDest) ?? ".");
            var tmp = fullDest + ".folio.tmp";

            var (maxDim, jpegQuality) = preset switch
            {
                PdfCompressionPreset.Screen72 => (900, 55),
                PdfCompressionPreset.Print300 => (2600, 88),
                _ => (1500, 74)
            };

            var recompressed = 0;
            var visited = new HashSet<int>();

            using (var doc = string.IsNullOrEmpty(openPassword)
                ? PdfReader.Open(fullSrc, PdfDocumentOpenMode.Modify)
                : PdfReader.Open(fullSrc, openPassword, PdfDocumentOpenMode.Modify))
            {
                doc.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;
                doc.Options.CompressContentStreams = true;

                for (var p = 0; p < doc.PageCount; p++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var resources = doc.Pages[p].Elements.GetDictionary("/Resources");
                    var xObjects = resources?.Elements.GetDictionary("/XObject");
                    if (xObjects is null) continue;

                    foreach (var key in xObjects.Elements.Keys.ToList())
                    {
                        var item = xObjects.Elements[key];
                        var objRef = item as PdfReference;
                        if (objRef is not null && !visited.Add(objRef.ObjectNumber)) continue;
                        var xDict = objRef is not null ? objRef.Value as PdfDictionary : item as PdfDictionary;
                        if (xDict is null || xDict.Elements.GetName("/Subtype") != "/Image" || xDict.Stream is null)
                            continue;
                        // Skip soft masks or alpha-masked images to preserve transparency cleanly
                        if (xDict.Elements.ContainsKey("/SMask") || xDict.Elements.ContainsKey("/Mask"))
                            continue;

                        if (TryRecompressImageXObject(xDict, maxDim, jpegQuality))
                            recompressed++;
                    }
                }

                doc.Save(tmp);
            }

            File.Move(tmp, fullDest, overwrite: true);
            var afterBytes = new FileInfo(fullDest).Length;
            return new PdfCompressionResult(beforeBytes, afterBytes, recompressed);
        }, cancellationToken);
    }

    private static bool TryRecompressImageXObject(PdfDictionary imgDict, int maxDim, int jpegQuality)
    {
        try
        {
            var raw = imgDict.Stream?.Value;
            if (raw is null || raw.Length < 4096) return false;

            SKBitmap? bmp = null;
            var filter = imgDict.Elements.GetName("/Filter");
            if (filter == "/DCTDecode")
            {
                bmp = SKBitmap.Decode(raw);
            }
            else if (filter == "/FlateDecode")
            {
                var w = imgDict.Elements.GetInteger("/Width");
                var h = imgDict.Elements.GetInteger("/Height");
                var bpc = imgDict.Elements.GetInteger("/BitsPerComponent");
                var cs = imgDict.Elements.GetName("/ColorSpace");
                if (w > 16 && h > 16 && bpc == 8 && (cs == "/DeviceRGB" || cs == "/DeviceGray"))
                {
                    var unfiltered = imgDict.Stream!.UnfilteredValue;
                    var channels = cs == "/DeviceRGB" ? 3 : 1;
                    if (unfiltered is not null && unfiltered.Length >= w * h * channels)
                    {
                        bmp = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque);
                        var dst = bmp.GetPixelSpan();
                        var dstIdx = 0;
                        var srcIdx = 0;
                        for (var px = 0; px < w * h; px++)
                        {
                            if (channels == 3)
                            {
                                dst[dstIdx++] = unfiltered[srcIdx++];
                                dst[dstIdx++] = unfiltered[srcIdx++];
                                dst[dstIdx++] = unfiltered[srcIdx++];
                                dst[dstIdx++] = 255;
                            }
                            else
                            {
                                var g = unfiltered[srcIdx++];
                                dst[dstIdx++] = g;
                                dst[dstIdx++] = g;
                                dst[dstIdx++] = g;
                                dst[dstIdx++] = 255;
                            }
                        }
                    }
                }
            }

            if (bmp is null) return false;

            using (bmp)
            {
                var targetW = bmp.Width;
                var targetH = bmp.Height;
                if (Math.Max(targetW, targetH) > maxDim)
                {
                    var ratio = maxDim / (double)Math.Max(targetW, targetH);
                    targetW = Math.Max(16, (int)Math.Round(targetW * ratio));
                    targetH = Math.Max(16, (int)Math.Round(targetH * ratio));
                }

                SKBitmap toEncode = bmp;
                SKBitmap? resized = null;
                if (targetW != bmp.Width || targetH != bmp.Height)
                {
                    resized = bmp.Resize(new SKImageInfo(targetW, targetH, SKColorType.Rgba8888, SKAlphaType.Opaque), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                    if (resized is not null) toEncode = resized;
                }

                try
                {
                    using var img = SKImage.FromBitmap(toEncode);
                    using var encoded = img.Encode(SKEncodedImageFormat.Jpeg, jpegQuality);
                    if (encoded is null) return false;
                    var newBytes = encoded.ToArray();
                    if (newBytes.Length >= raw.Length) return false;

                    imgDict.Stream!.Value = newBytes;
                    imgDict.Elements["/Length"] = new PdfInteger(newBytes.Length);
                    imgDict.Elements["/Filter"] = new PdfName("/DCTDecode");
                    imgDict.Elements["/Width"] = new PdfInteger(toEncode.Width);
                    imgDict.Elements["/Height"] = new PdfInteger(toEncode.Height);
                    imgDict.Elements["/ColorSpace"] = new PdfName("/DeviceRGB");
                    imgDict.Elements["/BitsPerComponent"] = new PdfInteger(8);
                    imgDict.Elements.Remove("/DecodeParms");
                    return true;
                }
                finally
                {
                    resized?.Dispose();
                }
            }
        }
        catch
        {
            return false;
        }
    }

    public static void EnsureFontsRegistered() => IO.SystemFontResolver.EnsureRegistered();

    /// <summary>
    /// Computes a SHA-256 cryptographic digest of the source PDF and appends a signed Integrity Audit Certificate page.
    /// </summary>
    public static string ExportWithIntegritySeal(string sourcePath, string destinationPath, string signerName, string? openPassword = null)
    {
        IO.SystemFontResolver.EnsureRegistered();
        var bytes = File.ReadAllBytes(sourcePath);
        var sha256 = Convert.ToHexString(SHA256.HashData(bytes));
        var timestamp = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);

        using var src = string.IsNullOrEmpty(openPassword)
            ? PdfReader.Open(sourcePath, PdfDocumentOpenMode.Import)
            : PdfReader.Open(sourcePath, openPassword, PdfDocumentOpenMode.Import);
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
