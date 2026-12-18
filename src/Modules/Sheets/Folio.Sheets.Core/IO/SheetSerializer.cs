using System.Text;
using System.Text.Json;
using Folio.Sheets.Core.Engine;
using Folio.Sheets.Core.Models;

namespace Folio.Sheets.Core.IO;

/// <summary>
/// Reads and atomically writes spreadsheets in RFC-4180 CSV or formula-preserving .fsheet JSON.
/// </summary>
public static class SheetSerializer
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private sealed record SheetFileDto(string Name, Dictionary<string, string> Cells);

    public static SheetModel Load(string filePath)
    {
        var ext = Path.GetExtension(filePath);
        if (string.Equals(ext, ".fsheet", StringComparison.OrdinalIgnoreCase))
            return LoadJson(filePath);

        return LoadCsv(filePath);
    }

    public static void Save(SheetModel model, string destinationPath)
    {
        var fullDest = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(fullDest) ?? ".";
        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");

        try
        {
            var ext = Path.GetExtension(fullDest);
            if (string.Equals(ext, ".fsheet", StringComparison.OrdinalIgnoreCase))
                WriteJson(model, tempPath);
            else
                WriteCsv(model, tempPath);

            File.Move(tempPath, fullDest, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* best-effort */ }
            }
            throw;
        }
    }

    public static SheetModel LoadCsv(string filePath)
    {
        var content = File.ReadAllText(filePath, Encoding.UTF8);
        var model = new SheetModel { Name = Path.GetFileNameWithoutExtension(filePath) };
        var cells = new List<KeyValuePair<CellAddress, string>>();
        var rows = ParseCsv(content);
        for (var r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            for (var c = 0; c < row.Count; c++)
            {
                if (!string.IsNullOrEmpty(row[c]))
                    cells.Add(new(new CellAddress(r, c), row[c]));
            }
        }
        model.LoadBulk(cells);
        return model;
    }

    public static List<List<string>> ParseCsv(string content)
    {
        var rows = new List<List<string>>();
        var currentRow = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < content.Length; i++)
        {
            var ch = content[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < content.Length && content[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }
            }
            else
            {
                if (ch == '"')
                {
                    inQuotes = true;
                }
                else if (ch == ',')
                {
                    currentRow.Add(field.ToString());
                    field.Clear();
                }
                else if (ch == '\r')
                {
                    if (i + 1 < content.Length && content[i + 1] == '\n') i++;
                    currentRow.Add(field.ToString());
                    field.Clear();
                    rows.Add(currentRow);
                    currentRow = [];
                }
                else if (ch == '\n')
                {
                    currentRow.Add(field.ToString());
                    field.Clear();
                    rows.Add(currentRow);
                    currentRow = [];
                }
                else
                {
                    field.Append(ch);
                }
            }
        }

        if (field.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(field.ToString());
            rows.Add(currentRow);
        }

        return rows;
    }

    private static void WriteCsv(SheetModel model, string path)
    {
        var (maxRow, maxCol) = model.GetUsedBounds();
        var sb = new StringBuilder();
        for (var r = 0; r <= maxRow; r++)
        {
            for (var c = 0; c <= maxCol; c++)
            {
                if (c > 0) sb.Append(',');
                var val = model.GetValue(new CellAddress(r, c)).FormatDisplay();
                sb.Append(EscapeCsvField(val));
            }
            sb.AppendLine();
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static string EscapeCsvField(string value)
    {
        if (value.Contains(',', StringComparison.Ordinal) ||
            value.Contains('"', StringComparison.Ordinal) ||
            value.Contains('\n', StringComparison.Ordinal) ||
            value.Contains('\r', StringComparison.Ordinal))
        {
            return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        }
        return value;
    }

    private static SheetModel LoadJson(string filePath)
    {
        var json = File.ReadAllText(filePath, Encoding.UTF8);
        var dto = JsonSerializer.Deserialize<SheetFileDto>(json, JsonOptions)
            ?? new SheetFileDto(Path.GetFileNameWithoutExtension(filePath), []);
        var model = new SheetModel { Name = string.IsNullOrWhiteSpace(dto.Name) ? "Sheet1" : dto.Name };
        var cells = new List<KeyValuePair<CellAddress, string>>();
        foreach (var (key, raw) in dto.Cells)
        {
            if (CellAddress.TryParse(key, out var addr))
                cells.Add(new(addr, raw));
        }
        model.LoadBulk(cells);
        return model;
    }

    private static void WriteJson(SheetModel model, string path)
    {
        var dict = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (addr, raw) in model.GetAllRawCells())
            dict[addr.ToA1()] = raw;

        var dto = new SheetFileDto(model.Name, new Dictionary<string, string>(dict));
        File.WriteAllText(path, JsonSerializer.Serialize(dto, JsonOptions), Encoding.UTF8);
    }
}
