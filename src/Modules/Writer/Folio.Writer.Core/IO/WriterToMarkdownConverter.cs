using System.Text;
using Folio.Core.Abstractions;
using Folio.Writer.Core.Models;

namespace Folio.Writer.Core.IO;

/// <summary>
/// Exports a Writer (.docx) document into clean GitHub-Flavored Markdown (.md).
/// Registered as an IDocumentConverter so any .docx can compile cleanly to Markdown.
/// </summary>
public sealed class WriterToMarkdownConverter : IDocumentConverter
{
    public string SourceExtension => ".docx";
    public string TargetExtension => ".md";
    public string DisplayName => "Word Document (.docx) to Markdown";

    public Task ConvertAsync(
        ConversionRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var model = DocxSerializer.Load(request.SourcePath);
            ExportToMarkdown(model, request.DestinationPath);
            progress?.Report(1.0);
        }, cancellationToken);
    }

    public static string ConvertToMarkdownString(WriterDocumentModel model)
    {
        var sb = new StringBuilder();
        var numbered = 0;

        foreach (var block in model.Blocks)
        {
            if (block.Kind != WriterBlockKind.NumberedItem)
                numbered = 0;

            var indent = new string(' ', Math.Clamp(block.IndentLevel, 0, 3) * 2);
            var text = FormatInline(block);

            switch (block.Kind)
            {
                case WriterBlockKind.Title:
                case WriterBlockKind.Heading1:
                    sb.Append("# ").AppendLine(text.Trim()).AppendLine();
                    break;
                case WriterBlockKind.Subtitle:
                    sb.Append('*').Append(text.Trim()).AppendLine("*").AppendLine();
                    break;
                case WriterBlockKind.Heading2:
                    sb.Append("## ").AppendLine(text.Trim()).AppendLine();
                    break;
                case WriterBlockKind.Heading3:
                    sb.Append("### ").AppendLine(text.Trim()).AppendLine();
                    break;
                case WriterBlockKind.Quote:
                    foreach (var line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
                        sb.Append("> ").AppendLine(line);
                    sb.AppendLine();
                    break;
                case WriterBlockKind.BulletItem:
                    sb.Append(indent).Append("- ").AppendLine(text.Trim());
                    break;
                case WriterBlockKind.NumberedItem:
                    numbered++;
                    sb.Append(indent).Append(numbered).Append(". ").AppendLine(text.Trim());
                    break;
                case WriterBlockKind.Divider:
                case WriterBlockKind.PageBreak:
                    sb.AppendLine("---").AppendLine();
                    break;
                case WriterBlockKind.Image:
                    var cap = string.IsNullOrWhiteSpace(block.ImageCaption) ? "Embedded Image" : block.ImageCaption.Trim();
                    sb.Append("![").Append(cap).AppendLine("](embedded-image.png)").AppendLine();
                    break;
                case WriterBlockKind.Table:
                    if (block.TableRows.Count > 0)
                    {
                        var cols = Math.Max(1, block.TableRows.Max(r => r.Count));
                        for (var r = 0; r < block.TableRows.Count; r++)
                        {
                            sb.Append('|');
                            for (var c = 0; c < cols; c++)
                            {
                                var cell = c < block.TableRows[r].Count ? block.TableRows[r][c] : string.Empty;
                                sb.Append(' ').Append(cell.Replace("|", "\\|", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal)).Append(" |");
                            }
                            sb.AppendLine();
                            if (r == 0)
                            {
                                sb.Append('|');
                                for (var c = 0; c < cols; c++) sb.Append(" --- |");
                                sb.AppendLine();
                            }
                        }
                        sb.AppendLine();
                    }
                    break;
                default:
                    if (!string.IsNullOrWhiteSpace(text))
                        sb.AppendLine(text).AppendLine();
                    break;
            }
        }

        if (model.Footnotes.Count > 0)
        {
            sb.AppendLine("---");
            foreach (var fn in model.Footnotes.OrderBy(f => f.Number))
                sb.Append("[^").Append(fn.Number).Append("]: ").AppendLine(fn.Text);
        }

        return sb.ToString().TrimEnd() + "\n";
    }

    public static void ExportToMarkdown(WriterDocumentModel model, string destinationPath)
    {
        var fullDest = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(fullDest) ?? ".";
        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");
        try
        {
            File.WriteAllText(tempPath, ConvertToMarkdownString(model), new UTF8Encoding(false));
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

    private static string FormatInline(WriterBlock block)
    {
        if (!block.HasRichRuns)
            return block.Text ?? string.Empty;

        var sb = new StringBuilder();
        foreach (var r in block.Runs)
        {
            if (r.RevisionKind == WriterRevisionKind.Deleted) continue;
            var chunk = r.Text;
            if (!string.IsNullOrWhiteSpace(r.HyperlinkUrl))
                chunk = $"[{chunk}]({r.HyperlinkUrl})";
            if (r.Strikethrough) chunk = $"~~{chunk}~~";
            if (r.Bold && r.Italic) chunk = $"***{chunk}***";
            else if (r.Bold) chunk = $"**{chunk}**";
            else if (r.Italic) chunk = $"*{chunk}*";
            sb.Append(chunk);
        }
        return sb.ToString();
    }
}
