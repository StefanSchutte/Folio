using System.Globalization;
using Folio.Pdf.Core.Models;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Exceptions;
using UglyToad.PdfPig.Outline;

namespace Folio.Pdf.Core.Services;

public interface IPdfDocumentLoader
{
    Task<PdfDocumentModel> LoadAsync(string filePath, CancellationToken cancellationToken = default);
    Task<PdfDocumentModel> LoadAsync(string filePath, string? password, CancellationToken cancellationToken = default);
}

public sealed class PdfDocumentLoader : IPdfDocumentLoader
{
    public Task<PdfDocumentModel> LoadAsync(string filePath, CancellationToken cancellationToken = default)
        => LoadAsync(filePath, null, cancellationToken);

    public Task<PdfDocumentModel> LoadAsync(string filePath, string? password, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            var fullPath = Path.GetFullPath(filePath);
            if (!File.Exists(fullPath))
                throw new FileNotFoundException("PDF file was not found.", fullPath);

            var fileInfo = new FileInfo(fullPath);
            var parseOpts = string.IsNullOrEmpty(password) ? new ParsingOptions() : new ParsingOptions { Password = password };

            UglyToad.PdfPig.PdfDocument document;
            try
            {
                document = UglyToad.PdfPig.PdfDocument.Open(fullPath, parseOpts);
            }
            catch (PdfDocumentEncryptedException)
            {
                if (!string.IsNullOrEmpty(password))
                    throw new UnauthorizedAccessException("Incorrect PDF password.");

                var lockedMeta = new PdfDocumentMetadata(
                    Title: Path.GetFileNameWithoutExtension(fullPath),
                    Author: null, Subject: null, Creator: null, Producer: null,
                    PageCount: 0, FileSizeBytes: fileInfo.Length);
                return new PdfDocumentModel(Guid.NewGuid().ToString("N"), fullPath, lockedMeta, [])
                {
                    IsLocked = true
                };
            }

            using (document)
            {
                var pages = new List<PdfPageInfo>(document.NumberOfPages);
                for (var i = 1; i <= document.NumberOfPages; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var page = document.GetPage(i);
                    pages.Add(new PdfPageInfo(
                        SourcePageIndex: i - 1,
                        WidthPoints: page.Width,
                        HeightPoints: page.Height,
                        RotationDegrees: 0));
                }

                var info = document.Information;
                var metadata = new PdfDocumentMetadata(
                    Title: NullIfWhiteSpace(info.Title),
                    Author: NullIfWhiteSpace(info.Author),
                    Subject: NullIfWhiteSpace(info.Subject),
                    Creator: NullIfWhiteSpace(info.Creator),
                    Producer: NullIfWhiteSpace(info.Producer),
                    PageCount: pages.Count,
                    FileSizeBytes: fileInfo.Length);

                var model = new PdfDocumentModel(Guid.NewGuid().ToString("N"), fullPath, metadata, pages)
                {
                    OpenPassword = string.IsNullOrEmpty(password) ? null : password,
                    IsLocked = false
                };

                if (document.TryGetBookmarks(out var bookmarks))
                    CollectBookmarks(bookmarks.Roots, 0, model.Bookmarks);

                TryReadAcroFormFieldsAndAnnots(fullPath, password, model);

                return model;
            }
        }, cancellationToken);
    }

    private static void TryReadAcroFormFieldsAndAnnots(string fullPath, string? password, PdfDocumentModel model)
    {
        try
        {
            using var sharpDoc = string.IsNullOrEmpty(password)
                ? PdfReader.Open(fullPath, PdfDocumentOpenMode.Import)
                : PdfReader.Open(fullPath, password, PdfDocumentOpenMode.Import);

            // 1. Read AcroForm fields (including nested /Kids trees, Radio, Dropdown, Signature)
            var acro = sharpDoc.Internals.Catalog.Elements.GetDictionary("/AcroForm");
            if (acro?.Elements.GetArray("/Fields") is { } rootFields)
            {
                foreach (var item in rootFields.Elements)
                {
                    if (ResolveDict(item) is { } fieldDict)
                        CollectFieldRecursive(fieldDict, parentPrefix: null, inheritedFt: null, model.FormFields);
                }
            }

            // 2. Read standards-compliant PDF /Annots (/Highlight, /Square, /Circle, /FreeText, /Ink, /Text + /IRT reply threads)
            for (var pIdx = 0; pIdx < Math.Min(sharpDoc.PageCount, model.Pages.Count); pIdx++)
            {
                var pdfPage = sharpDoc.Pages[pIdx];
                var pageInfo = model.Pages[pIdx];
                var pw = Math.Max(1.0, pdfPage.Width.Point);
                var ph = Math.Max(1.0, pdfPage.Height.Point);
                var annots = pdfPage.Elements.GetArray("/Annots");
                if (annots is null) continue;

                var stickyByKey = new Dictionary<string, StickyNoteAnnotation>(StringComparer.Ordinal);
                var stickyByObjNum = new Dictionary<int, StickyNoteAnnotation>();
                var pendingReplies = new List<(string? IrtName, int? IrtObjNum, StickyNoteReply Reply)>();

                foreach (var item in annots.Elements)
                {
                    var dict = ResolveDict(item);
                    if (dict is null) continue;
                    var subtype = dict.Elements.GetName("/Subtype");
                    if (string.IsNullOrEmpty(subtype) || subtype == "/Widget" || subtype == "/Link") continue;

                    var rect = ReadNormalizedRect(dict.Elements.GetArray("/Rect"), pw, ph);
                    var colorHex = ReadColorHex(dict.Elements.GetArray("/C"), "#FACC15");
                    var id = dict.Elements.GetString("/NM");
                    if (string.IsNullOrWhiteSpace(id)) id = Guid.NewGuid().ToString("N");
                    var objNum = (item as PdfReference)?.ObjectNumber;

                    switch (subtype)
                    {
                        case "/Highlight" when rect.HasValue:
                            pageInfo.Annotations.Add(new HighlightAnnotation(id, rect.Value, colorHex));
                            break;
                        case "/Square" when rect.HasValue:
                            pageInfo.Annotations.Add(new RectAnnotation(id, rect.Value, colorHex));
                            break;
                        case "/Circle" when rect.HasValue:
                            pageInfo.Annotations.Add(new EllipseAnnotation(id, rect.Value, colorHex));
                            break;
                        case "/FreeText" when rect.HasValue:
                        {
                            var contents = dict.Elements.GetString("/Contents") ?? string.Empty;
                            if (!string.IsNullOrWhiteSpace(contents))
                                pageInfo.Annotations.Add(new TextAnnotation(id, rect.Value.X, rect.Value.Y, contents, 13, colorHex));
                            break;
                        }
                        case "/Ink":
                        {
                            var inkList = dict.Elements.GetArray("/InkList");
                            if (inkList is { Elements.Count: > 0 } && inkList.Elements[0] is PdfArray strokeArr && strokeArr.Elements.Count >= 4)
                            {
                                var pts = new List<NormalizedPoint>();
                                for (var k = 0; k + 1 < strokeArr.Elements.Count; k += 2)
                                {
                                    var px = ReadPdfNumber(strokeArr.Elements[k]);
                                    var py = ReadPdfNumber(strokeArr.Elements[k + 1]);
                                    pts.Add(new NormalizedPoint(Math.Clamp(px / pw, 0, 1), Math.Clamp(1.0 - py / ph, 0, 1)));
                                }
                                if (pts.Count >= 2)
                                    pageInfo.Annotations.Add(new InkAnnotation(id, pts, colorHex));
                            }
                            break;
                        }
                        case "/Text" when rect.HasValue:
                        {
                            var contents = dict.Elements.GetString("/Contents") ?? string.Empty;
                            var author = dict.Elements.GetString("/T");
                            if (string.IsNullOrWhiteSpace(author)) author = "Reviewer";

                            if (dict.Elements.TryGetValue("/IRT", out var irtVal))
                            {
                                var irtRef = irtVal as PdfReference;
                                var irtDict = ResolveDict(irtVal);
                                var irtNm = irtDict?.Elements.GetString("/NM");
                                pendingReplies.Add((irtNm, irtRef?.ObjectNumber, new StickyNoteReply(id, author, DateTimeOffset.UtcNow, contents)));
                            }
                            else
                            {
                                var state = dict.Elements.GetString("/State");
                                var resolved = string.Equals(state, "Completed", StringComparison.OrdinalIgnoreCase) ||
                                               string.Equals(state, "Accepted", StringComparison.OrdinalIgnoreCase);
                                var note = new StickyNoteAnnotation(id, rect.Value.X, rect.Value.Y, contents, author, colorHex, resolved, []);
                                pageInfo.Annotations.Add(note);
                                stickyByKey[id] = note;
                                if (objNum.HasValue) stickyByObjNum[objNum.Value] = note;
                            }
                            break;
                        }
                    }
                }

                foreach (var (irtNm, irtObjNum, reply) in pendingReplies)
                {
                    StickyNoteAnnotation? parent = null;
                    if (!string.IsNullOrEmpty(irtNm)) stickyByKey.TryGetValue(irtNm, out parent);
                    if (parent is null && irtObjNum.HasValue) stickyByObjNum.TryGetValue(irtObjNum.Value, out parent);
                    parent?.Replies?.Add(reply);
                }
            }
        }
        catch
        {
            // Non-fatal: partial/non-standard PDFs still open normally.
        }
    }

    private static void CollectFieldRecursive(PdfDictionary dict, string? parentPrefix, string? inheritedFt, List<PdfFormFieldInfo> target)
    {
        var partialName = dict.Elements.GetString("/T");
        var fullName = string.IsNullOrWhiteSpace(partialName)
            ? parentPrefix
            : (string.IsNullOrWhiteSpace(parentPrefix) ? partialName : $"{parentPrefix}.{partialName}");
        var ft = dict.Elements.GetName("/FT");
        if (string.IsNullOrEmpty(ft)) ft = inheritedFt;

        var kids = dict.Elements.GetArray("/Kids");
        var isRadio = ft == "/Btn" && ((dict.Elements.GetInteger("/Ff") & 32768) != 0);

        // If /Kids contains non-widget child fields (nested field hierarchy), recurse!
        if (kids is { Elements.Count: > 0 } && !isRadio)
        {
            var hasNamedChildren = false;
            foreach (var k in kids.Elements)
            {
                var kd = ResolveDict(k);
                if (kd is not null && !string.IsNullOrWhiteSpace(kd.Elements.GetString("/T")))
                {
                    hasNamedChildren = true;
                    CollectFieldRecursive(kd, fullName, ft, target);
                }
            }
            if (hasNamedChildren) return;
        }

        if (string.IsNullOrWhiteSpace(fullName) || string.IsNullOrEmpty(ft)) return;

        var valStr = ReadPdfValueAsString(dict.Elements["/V"]);
        var options = new List<string>();
        if (dict.Elements.GetArray("/Opt") is { } optArr)
        {
            foreach (var o in optArr.Elements)
            {
                if (o is PdfString ps) options.Add(ps.Value);
                else if (o is PdfArray pair && pair.Elements.Count > 0 && pair.Elements[0] is PdfString ps2) options.Add(ps2.Value);
            }
        }

        if (ft == "/Btn")
        {
            if (isRadio)
            {
                if (kids is not null)
                {
                    foreach (var k in kids.Elements)
                    {
                        var kd = ResolveDict(k);
                        var apN = kd?.Elements.GetDictionary("/AP")?.Elements.GetDictionary("/N");
                        if (apN is not null)
                        {
                            foreach (var key in apN.Elements.Keys)
                            {
                                var clean = key.TrimStart('/');
                                if (!string.Equals(clean, "Off", StringComparison.OrdinalIgnoreCase) && !options.Contains(clean))
                                    options.Add(clean);
                            }
                        }
                    }
                }
                target.Add(new PdfFormFieldInfo
                {
                    Name = fullName,
                    FieldType = "Radio",
                    Kind = PdfFormFieldKind.RadioGroup,
                    Value = valStr.TrimStart('/'),
                    Options = options
                });
            }
            else
            {
                var isChecked = !string.IsNullOrEmpty(valStr) && !string.Equals(valStr.TrimStart('/'), "Off", StringComparison.OrdinalIgnoreCase);
                target.Add(new PdfFormFieldInfo
                {
                    Name = fullName,
                    FieldType = "Checkbox",
                    Kind = PdfFormFieldKind.CheckBox,
                    IsCheckBox = true,
                    IsChecked = isChecked,
                    Value = isChecked ? "Yes" : "Off"
                });
            }
        }
        else if (ft == "/Ch")
        {
            target.Add(new PdfFormFieldInfo
            {
                Name = fullName,
                FieldType = "Dropdown",
                Kind = PdfFormFieldKind.Dropdown,
                Value = valStr,
                Options = options
            });
        }
        else if (ft == "/Sig")
        {
            target.Add(new PdfFormFieldInfo
            {
                Name = fullName,
                FieldType = "Signature",
                Kind = PdfFormFieldKind.Signature,
                Value = string.IsNullOrEmpty(valStr) ? "(Unsigned)" : valStr
            });
        }
        else if (ft == "/Tx")
        {
            target.Add(new PdfFormFieldInfo
            {
                Name = fullName,
                FieldType = "Text",
                Kind = PdfFormFieldKind.Text,
                Value = valStr
            });
        }
    }

    private static PdfDictionary? ResolveDict(PdfItem? item) => item switch
    {
        PdfDictionary d => d,
        PdfReference r => r.Value as PdfDictionary,
        _ => null
    };

    private static string ReadPdfValueAsString(PdfItem? item) => item switch
    {
        PdfString s => s.Value ?? string.Empty,
        PdfName n => n.Value?.TrimStart('/') ?? string.Empty,
        _ => string.Empty
    };

    private static double ReadPdfNumber(PdfItem? item) => item switch
    {
        PdfReal r => r.Value,
        PdfInteger i => i.Value,
        _ => 0
    };

    private static NormalizedRect? ReadNormalizedRect(PdfArray? arr, double pw, double ph)
    {
        if (arr is null || arr.Elements.Count < 4) return null;
        var x1 = ReadPdfNumber(arr.Elements[0]);
        var y1 = ReadPdfNumber(arr.Elements[1]);
        var x2 = ReadPdfNumber(arr.Elements[2]);
        var y2 = ReadPdfNumber(arr.Elements[3]);
        var left = Math.Clamp(Math.Min(x1, x2) / pw, 0, 1);
        var right = Math.Clamp(Math.Max(x1, x2) / pw, 0, 1);
        var top = Math.Clamp(1.0 - Math.Max(y1, y2) / ph, 0, 1);
        var bottom = Math.Clamp(1.0 - Math.Min(y1, y2) / ph, 0, 1);
        return new NormalizedRect(left, top, Math.Max(0.01, right - left), Math.Max(0.01, bottom - top));
    }

    private static string ReadColorHex(PdfArray? arr, string fallback)
    {
        if (arr is null || arr.Elements.Count < 3) return fallback;
        var r = Math.Clamp((int)Math.Round(ReadPdfNumber(arr.Elements[0]) * 255), 0, 255);
        var g = Math.Clamp((int)Math.Round(ReadPdfNumber(arr.Elements[1]) * 255), 0, 255);
        var b = Math.Clamp((int)Math.Round(ReadPdfNumber(arr.Elements[2]) * 255), 0, 255);
        return string.Create(CultureInfo.InvariantCulture, $"#{r:X2}{g:X2}{b:X2}");
    }

    private static void CollectBookmarks(IEnumerable<BookmarkNode> nodes, int level, List<PdfBookmarkItem> acc)
    {
        foreach (var node in nodes)
        {
            if (node is DocumentBookmarkNode docNode && !string.IsNullOrWhiteSpace(docNode.Title))
                acc.Add(new PdfBookmarkItem(docNode.Title.Trim(), docNode.PageNumber, level));
            if (node.Children.Count > 0)
                CollectBookmarks(node.Children, level + 1, acc);
        }
    }

    private static string? NullIfWhiteSpace(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
