using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Folio.Writer.Core.IO;
using Folio.Writer.Core.Models;

namespace Folio.Writer.Core.Services;

public sealed record MailMergeDataSet(
    IReadOnlyList<string> Headers,
    IReadOnlyList<Dictionary<string, string>> Records);

/// <summary>
/// Loads tabular records from .csv or .xlsx and generates personalized .docx / .pdf
/// documents by replacing {{FieldName}} merge tags across headers, body, runs, and tables.
/// </summary>
public static class MailMergeService
{
    private static readonly Regex MergeTagRegex = new(@"\{\{\s*([^{}]+?)\s*\}\}", RegexOptions.Compiled);

    public static MailMergeDataSet LoadData(string dataFilePath)
    {
        var ext = Path.GetExtension(dataFilePath).ToLowerInvariant();
        if (ext == ".xlsx")
            return LoadXlsx(dataFilePath);
        return LoadCsv(dataFilePath);
    }

    public static WriterDocumentModel ApplyRecord(WriterDocumentModel template, IReadOnlyDictionary<string, string> record)
    {
        string ReplaceTags(string? input)
        {
            if (string.IsNullOrEmpty(input)) return string.Empty;
            return MergeTagRegex.Replace(input, match =>
            {
                var key = match.Groups[1].Value.Trim();
                return record.TryGetValue(key, out var val) ? val : match.Value;
            });
        }

        var merged = new WriterDocumentModel
        {
            Title = ReplaceTags(template.Title),
            HeaderText = ReplaceTags(template.HeaderText),
            FooterText = ReplaceTags(template.FooterText),
            ShowPageNumbers = template.ShowPageNumbers,
            LineSpacing = template.LineSpacing,
            PageSetup = template.PageSetup with { }
        };

        foreach (var block in template.Blocks)
        {
            var copy = block.Clone();
            copy.Text = ReplaceTags(copy.Text);
            if (copy.HasRichRuns)
            {
                copy.Runs = copy.Runs.Select(r => r with { Text = ReplaceTags(r.Text) }).ToList();
                copy.Text = string.Concat(copy.Runs.Select(r => r.Text));
            }
            for (var r = 0; r < copy.TableRows.Count; r++)
            {
                for (var c = 0; c < copy.TableRows[r].Count; c++)
                    copy.TableRows[r][c] = ReplaceTags(copy.TableRows[r][c]);
            }
            merged.Blocks.Add(copy);
        }

        return merged;
    }

    public static Task<int> RunBatchMergeAsync(
        WriterDocumentModel template,
        string dataFilePath,
        string outputFolder,
        bool exportPdf = false,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var data = LoadData(dataFilePath);
            Directory.CreateDirectory(outputFolder);
            var baseTitle = string.IsNullOrWhiteSpace(template.Title) ? "Merged" : template.Title;
            var count = 0;

            for (var i = 0; i < data.Records.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var rec = data.Records[i];
                var merged = ApplyRecord(template, rec);

                var suffix = data.Headers.Count > 0 && rec.TryGetValue(data.Headers[0], out var firstVal) && !string.IsNullOrWhiteSpace(firstVal)
                    ? SanitizeFileName(firstVal)
                    : string.Create(CultureInfo.InvariantCulture, $"Record_{i + 1:D3}");

                var fileStem = $"{SanitizeFileName(baseTitle)}_{suffix}";
                if (exportPdf)
                    WriterToPdfConverter.ExportToPdf(merged, merged.Title, Path.Combine(outputFolder, fileStem + ".pdf"), cancellationToken);
                else
                    DocxSerializer.Save(merged, Path.Combine(outputFolder, fileStem + ".docx"));
                count++;
            }

            return count;
        }, cancellationToken);
    }

    private static MailMergeDataSet LoadXlsx(string filePath)
    {
        using var wb = new XLWorkbook(filePath);
        var ws = wb.Worksheets.First();
        var used = ws.RangeUsed();
        if (used is null) return new MailMergeDataSet([], []);

        var firstRow = used.FirstRow().RowNumber();
        var lastRow = used.LastRow().RowNumber();
        var firstCol = used.FirstColumn().ColumnNumber();
        var lastCol = used.LastColumn().ColumnNumber();

        var headers = new List<string>();
        for (var c = firstCol; c <= lastCol; c++)
            headers.Add(ws.Cell(firstRow, c).GetFormattedString().Trim());

        var records = new List<Dictionary<string, string>>();
        for (var r = firstRow + 1; r <= lastRow; r++)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var any = false;
            for (var c = firstCol; c <= lastCol; c++)
            {
                var h = headers[c - firstCol];
                if (string.IsNullOrEmpty(h)) continue;
                var val = ws.Cell(r, c).GetFormattedString();
                if (!string.IsNullOrWhiteSpace(val)) any = true;
                dict[h] = val;
            }
            if (any) records.Add(dict);
        }

        return new MailMergeDataSet(headers.Where(h => !string.IsNullOrEmpty(h)).ToList(), records);
    }

    private static MailMergeDataSet LoadCsv(string filePath)
    {
        var lines = File.ReadAllLines(filePath, Encoding.UTF8);
        if (lines.Length == 0) return new MailMergeDataSet([], []);

        var headers = ParseCsvLine(lines[0]).Select(h => h.Trim()).ToList();
        var records = new List<Dictionary<string, string>>();
        for (var i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var cols = ParseCsvLine(lines[i]);
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var c = 0; c < headers.Count; c++)
            {
                if (string.IsNullOrEmpty(headers[c])) continue;
                dict[headers[c]] = c < cols.Count ? cols[c] : string.Empty;
            }
            records.Add(dict);
        }
        return new MailMergeDataSet(headers.Where(h => !string.IsNullOrEmpty(h)).ToList(), records);
    }

    private static List<string> ParseCsvLine(string line)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                    else inQuotes = false;
                }
                else sb.Append(ch);
            }
            else if (ch == '"') inQuotes = true;
            else if (ch == ',') { result.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(ch);
        }
        result.Add(sb.ToString());
        return result;
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Where(c => !invalid.Contains(c)).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(clean) ? "Document" : clean;
    }
}
