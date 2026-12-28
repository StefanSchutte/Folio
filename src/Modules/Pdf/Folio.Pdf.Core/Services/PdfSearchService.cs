using System.Text;
using System.Text.RegularExpressions;
using Folio.Pdf.Core.Models;
using UglyToad.PdfPig;

namespace Folio.Pdf.Core.Services;

public interface IPdfSearchService
{
    Task<IReadOnlyList<PdfSearchMatch>> SearchAsync(
        PdfDocumentModel model,
        string query,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PdfSearchMatch>> SearchAsync(
        PdfDocumentModel model,
        string query,
        bool useRegex,
        CancellationToken cancellationToken = default);

    Task<PdfTextSelectionResult?> ExtractTextInRegionAsync(
        PdfDocumentModel model,
        string pageId,
        NormalizedRect region,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Full-text &amp; regex search plus region-based text extraction backed by PdfPig with normalized top-left bounding boxes.
/// Handles multi-word phrase queries, regex patterns (SSN/emails/IBANs), page order, and user delta rotation.
/// </summary>
public sealed class PdfSearchService : IPdfSearchService
{
    private readonly record struct IndexedWord(string Text, int StartChar, int EndChar, NormalizedRect Rect);
    private sealed record IndexedPage(string FullText, List<IndexedWord> Words);

    private readonly object _cacheGate = new();
    private readonly Dictionary<(string FilePath, int SourcePageIndex), IndexedPage> _pageCache = new();

    public Task<IReadOnlyList<PdfSearchMatch>> SearchAsync(
        PdfDocumentModel model,
        string query,
        CancellationToken cancellationToken = default)
        => SearchAsync(model, query, useRegex: false, cancellationToken);

    public Task<IReadOnlyList<PdfSearchMatch>> SearchAsync(
        PdfDocumentModel model,
        string query,
        bool useRegex,
        CancellationToken cancellationToken = default)
    {
        var term = query.Trim();
        if (string.IsNullOrEmpty(term))
            return Task.FromResult<IReadOnlyList<PdfSearchMatch>>(Array.Empty<PdfSearchMatch>());

        Regex? regex = null;
        if (useRegex)
        {
            try { regex = new Regex(term, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)); }
            catch { return Task.FromResult<IReadOnlyList<PdfSearchMatch>>(Array.Empty<PdfSearchMatch>()); }
        }

        var pagesSnapshot = model.Pages
            .Select(p => (p.Id, SourcePath: p.SourceFilePath ?? model.FilePath, p.SourcePageIndex, p.RotationDegrees, p.IsBlankPage))
            .ToList();

        var openPwd = model.OpenPassword;
        var modelPath = model.FilePath;
        var pathComp = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        return Task.Run<IReadOnlyList<PdfSearchMatch>>(() =>
        {
            var results = new List<PdfSearchMatch>();
            var globalIndex = 0;

            for (var i = 0; i < pagesSnapshot.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var pageInfo = pagesSnapshot[i];
                if (pageInfo.IsBlankPage || pageInfo.SourcePageIndex < 0) continue;

                var pwd = string.Equals(pageInfo.SourcePath, modelPath, pathComp) ? openPwd : null;
                var indexed = GetOrBuildPageIndex(pageInfo.SourcePath, pageInfo.SourcePageIndex, pwd, cancellationToken);

                if (regex is not null)
                {
                    foreach (Match m in regex.Matches(indexed.FullText))
                    {
                        if (!m.Success || m.Length == 0) continue;
                        AddMatch(indexed, pageInfo.Id, i, pageInfo.RotationDegrees, m.Index, m.Length, results, ref globalIndex);
                    }
                }
                else
                {
                    var searchStart = 0;
                    while (searchStart < indexed.FullText.Length)
                    {
                        var found = indexed.FullText.IndexOf(term, searchStart, StringComparison.OrdinalIgnoreCase);
                        if (found < 0) break;
                        AddMatch(indexed, pageInfo.Id, i, pageInfo.RotationDegrees, found, term.Length, results, ref globalIndex);
                        searchStart = found + Math.Max(1, term.Length);
                    }
                }
            }

            return results;
        }, cancellationToken);
    }

    public Task<PdfTextSelectionResult?> ExtractTextInRegionAsync(
        PdfDocumentModel model,
        string pageId,
        NormalizedRect region,
        CancellationToken cancellationToken = default)
    {
        var pageInfo = model.Pages.FirstOrDefault(p => p.Id == pageId);
        if (pageInfo is null || pageInfo.IsBlankPage || pageInfo.SourcePageIndex < 0)
            return Task.FromResult<PdfTextSelectionResult?>(null);

        var sourcePath = pageInfo.SourceFilePath ?? model.FilePath;
        var sourceIdx = pageInfo.SourcePageIndex;
        var rot = pageInfo.RotationDegrees;
        var pathComp = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var pwd = string.Equals(sourcePath, model.FilePath, pathComp) ? model.OpenPassword : null;

        return Task.Run<PdfTextSelectionResult?>(() =>
        {
            var indexed = GetOrBuildPageIndex(sourcePath, sourceIdx, pwd, cancellationToken);
            var matchedWords = new List<(string Text, NormalizedRect Rect)>();
            foreach (var word in indexed.Words)
            {
                var wr = RotateNormalizedRect(word.Rect, rot);
                var overlaps = wr.X <= region.Right && wr.Right >= region.X &&
                               wr.Y <= region.Bottom && wr.Bottom >= region.Y;
                if (overlaps)
                    matchedWords.Add((word.Text, wr));
            }

            if (matchedWords.Count == 0) return null;

            var text = string.Join(" ", matchedWords.Select(w => w.Text));
            var rects = matchedWords.Select(w => w.Rect).ToList();
            var minX = rects.Min(r => r.X);
            var minY = rects.Min(r => r.Y);
            var maxR = rects.Max(r => r.Right);
            var maxB = rects.Max(r => r.Bottom);
            return new PdfTextSelectionResult(pageId, text, rects, new NormalizedRect(minX, minY, maxR - minX, maxB - minY));
        }, cancellationToken);
    }

    private static void AddMatch(
        IndexedPage indexed,
        string pageId,
        int logicalPageIndex,
        int rotationDegrees,
        int found,
        int matchLen,
        List<PdfSearchMatch> results,
        ref int globalIndex)
    {
        var foundEnd = found + matchLen;
        var rects = new List<NormalizedRect>();
        foreach (var word in indexed.Words)
        {
            if (word.EndChar <= found) continue;
            if (word.StartChar >= foundEnd) break;
            rects.Add(RotateNormalizedRect(word.Rect, rotationDegrees));
        }

        if (rects.Count > 0)
        {
            var snippetStart = Math.Max(0, found - 24);
            var snippetLen = Math.Min(indexed.FullText.Length - snippetStart, matchLen + 48);
            var snippet = indexed.FullText.Substring(snippetStart, snippetLen).Trim();
            results.Add(new PdfSearchMatch(pageId, logicalPageIndex, globalIndex++, snippet, rects));
        }
    }

    private IndexedPage GetOrBuildPageIndex(string filePath, int sourcePageIndex, string? password, CancellationToken cancellationToken)
    {
        var key = (filePath, sourcePageIndex);
        lock (_cacheGate)
        {
            if (_pageCache.TryGetValue(key, out var cached))
                return cached;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var batch = new Dictionary<int, IndexedPage>();
        using (var doc = string.IsNullOrEmpty(password)
            ? PdfDocument.Open(filePath)
            : PdfDocument.Open(filePath, new ParsingOptions { Password = password }))
        {
            for (var p = 1; p <= doc.NumberOfPages; p++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = doc.GetPage(p);
                var crop = page.CropBox.Bounds;
                var originX = crop.Left;
                var originY = crop.Bottom;
                var w = Math.Max(1, crop.Width > 0 ? crop.Width : page.Width);
                var h = Math.Max(1, crop.Height > 0 ? crop.Height : page.Height);
                var sb = new StringBuilder();
                var words = new List<IndexedWord>();

                foreach (var word in page.GetWords())
                {
                    if (sb.Length > 0) sb.Append(' ');
                    var start = sb.Length;
                    sb.Append(word.Text);
                    var end = sb.Length;

                    var box = word.BoundingBox;
                    var nx = Math.Clamp((box.Left - originX) / w, 0, 1);
                    var ny = Math.Clamp((h - (box.Top - originY)) / h, 0, 1);
                    var nw = Math.Clamp(box.Width / w, 0, 1 - nx);
                    var nh = Math.Clamp(box.Height / h, 0, 1 - ny);
                    words.Add(new IndexedWord(word.Text, start, end, new NormalizedRect(nx, ny, nw, nh)));
                }

                batch[p - 1] = new IndexedPage(sb.ToString(), words);
            }
        }

        lock (_cacheGate)
        {
            foreach (var (idx, ip) in batch)
                _pageCache[(filePath, idx)] = ip;
            return _pageCache[key];
        }
    }

    public void InvalidateFile(string filePath)
    {
        lock (_cacheGate)
        {
            var keys = _pageCache.Keys
                .Where(k => string.Equals(k.FilePath, filePath, StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (var k in keys)
                _pageCache.Remove(k);
        }
    }

    private static NormalizedRect RotateNormalizedRect(NormalizedRect r, int rotationDegrees)
    {
        return PdfPageInfo.NormalizeRotation(rotationDegrees) switch
        {
            90 => new NormalizedRect(1 - r.Bottom, r.X, r.Height, r.Width),
            180 => new NormalizedRect(1 - r.Right, 1 - r.Bottom, r.Width, r.Height),
            270 => new NormalizedRect(r.Y, 1 - r.Right, r.Height, r.Width),
            _ => r
        };
    }
}
