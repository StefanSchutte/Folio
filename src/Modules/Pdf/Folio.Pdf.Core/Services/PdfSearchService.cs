using System.Text;
using Folio.Pdf.Core.Models;
using UglyToad.PdfPig;

namespace Folio.Pdf.Core.Services;

public interface IPdfSearchService
{
    Task<IReadOnlyList<PdfSearchMatch>> SearchAsync(
        PdfDocumentModel model,
        string query,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Full-text search backed by PdfPig with normalized top-left bounding boxes.
/// Handles multi-word phrase queries across page order and user delta rotation.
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
    {
        var term = query.Trim();
        if (string.IsNullOrEmpty(term))
            return Task.FromResult<IReadOnlyList<PdfSearchMatch>>(Array.Empty<PdfSearchMatch>());

        var pagesSnapshot = model.Pages
            .Select(p => (p.Id, SourcePath: p.SourceFilePath ?? model.FilePath, p.SourcePageIndex, p.RotationDegrees))
            .ToList();

        return Task.Run<IReadOnlyList<PdfSearchMatch>>(() =>
        {
            var results = new List<PdfSearchMatch>();
            var globalIndex = 0;

            for (var i = 0; i < pagesSnapshot.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var pageInfo = pagesSnapshot[i];
                var indexed = GetOrBuildPageIndex(pageInfo.SourcePath, pageInfo.SourcePageIndex, cancellationToken);

                var searchStart = 0;
                while (searchStart < indexed.FullText.Length)
                {
                    var found = indexed.FullText.IndexOf(term, searchStart, StringComparison.OrdinalIgnoreCase);
                    if (found < 0)
                        break;

                    var foundEnd = found + term.Length;
                    var rects = new List<NormalizedRect>();
                    foreach (var word in indexed.Words)
                    {
                        if (word.EndChar <= found) continue;
                        if (word.StartChar >= foundEnd) break;
                        rects.Add(RotateNormalizedRect(word.Rect, pageInfo.RotationDegrees));
                    }

                    if (rects.Count > 0)
                    {
                        var snippetStart = Math.Max(0, found - 24);
                        var snippetLen = Math.Min(indexed.FullText.Length - snippetStart, term.Length + 48);
                        var snippet = indexed.FullText.Substring(snippetStart, snippetLen).Trim();
                        results.Add(new PdfSearchMatch(pageInfo.Id, i, globalIndex++, snippet, rects));
                    }

                    searchStart = found + Math.Max(1, term.Length);
                }
            }

            return results;
        }, cancellationToken);
    }

    private IndexedPage GetOrBuildPageIndex(string filePath, int sourcePageIndex, CancellationToken cancellationToken)
    {
        var key = (filePath, sourcePageIndex);
        lock (_cacheGate)
        {
            if (_pageCache.TryGetValue(key, out var cached))
                return cached;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var batch = new Dictionary<int, IndexedPage>();
        using (var doc = PdfDocument.Open(filePath))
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
                    // PdfPig uses bottom-left origin; convert relative to CropBox to normalized top-left [0..1].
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
            {
                _pageCache[(filePath, idx)] = ip;
            }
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
