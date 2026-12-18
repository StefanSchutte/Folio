using Folio.Pdf.Core.Models;
using UglyToad.PdfPig;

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

            return new PdfDocumentModel(Guid.NewGuid().ToString("N"), fullPath, metadata, pages);
        }, cancellationToken);
    }

    private static string? NullIfWhiteSpace(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
