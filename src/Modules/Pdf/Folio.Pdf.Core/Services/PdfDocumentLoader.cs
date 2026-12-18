using Folio.Pdf.Core.Models;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Outline;

namespace Folio.Pdf.Core.Services;

public interface IPdfDocumentLoader
{
    Task<PdfDocumentModel> LoadAsync(string filePath, CancellationToken cancellationToken = default);
}

public sealed class PdfDocumentLoader : IPdfDocumentLoader
{
    public Task<PdfDocumentModel> LoadAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            var fullPath = Path.GetFullPath(filePath);
            if (!File.Exists(fullPath))
                throw new FileNotFoundException("PDF file was not found.", fullPath);

            var fileInfo = new FileInfo(fullPath);
            using var document = PdfDocument.Open(fullPath);

            var pages = new List<PdfPageInfo>(document.NumberOfPages);
            for (var i = 1; i <= document.NumberOfPages; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = document.GetPage(i);
                pages.Add(new PdfPageInfo(
                    SourcePageIndex: i - 1,
                    WidthPoints: page.Width,
                    HeightPoints: page.Height,
                    RotationDegrees: 0)); // PDFium already applies intrinsic page rotation; track user delta here.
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

            var model = new PdfDocumentModel(Guid.NewGuid().ToString("N"), fullPath, metadata, pages);
            if (document.TryGetBookmarks(out var bookmarks))
            {
                CollectBookmarks(bookmarks.Roots, 0, model.Bookmarks);
            }

            return model;
        }, cancellationToken);
    }

    private static void CollectBookmarks(IEnumerable<BookmarkNode> nodes, int level, List<PdfBookmarkItem> acc)
    {
        foreach (var node in nodes)
        {
            if (node is DocumentBookmarkNode docNode && !string.IsNullOrWhiteSpace(docNode.Title))
            {
                acc.Add(new PdfBookmarkItem(docNode.Title.Trim(), docNode.PageNumber, level));
            }
            if (node.Children.Count > 0)
            {
                CollectBookmarks(node.Children, level + 1, acc);
            }
        }
    }

    private static string? NullIfWhiteSpace(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
