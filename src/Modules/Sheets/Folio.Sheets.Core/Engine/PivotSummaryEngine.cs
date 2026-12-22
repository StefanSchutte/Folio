using System.Globalization;
using Folio.Sheets.Core.Models;

namespace Folio.Sheets.Core.Engine;

public enum PivotAggregation
{
    Sum,
    Average,
    Count,
    Min,
    Max
}

/// <summary>
/// Groups tabular sheet rows by a key column and computes aggregated summary sheets
/// with live Grand Total formulas.
/// </summary>
public static class PivotSummaryEngine
{
    public static SheetModel BuildPivot(
        SheetModel source,
        int groupByColumn,
        int valueColumn,
        PivotAggregation aggregation = PivotAggregation.Sum,
        string? sheetName = null)
    {
        var (maxRow, _) = source.GetUsedBounds();
        var groupHeader = source.GetFormattedValue(new CellAddress(0, groupByColumn));
        if (string.IsNullOrWhiteSpace(groupHeader)) groupHeader = $"Column {CellAddress.ColumnToLetters(groupByColumn)}";
        var valueHeader = source.GetFormattedValue(new CellAddress(0, valueColumn));
        if (string.IsNullOrWhiteSpace(valueHeader)) valueHeader = $"Column {CellAddress.ColumnToLetters(valueColumn)}";

        var buckets = new Dictionary<string, List<double>>(StringComparer.OrdinalIgnoreCase);
        var keyOrder = new List<string>();

        for (var r = 1; r <= maxRow; r++)
        {
            var rawKey = source.GetFormattedValue(new CellAddress(r, groupByColumn)).Trim();
            if (string.IsNullOrEmpty(rawKey)) continue;
            // Skip obvious summary rows like "Total" or "Average"
            if (rawKey.Equals("Total", StringComparison.OrdinalIgnoreCase) ||
                rawKey.Equals("Grand Total", StringComparison.OrdinalIgnoreCase))
                continue;

            var val = source.GetValue(new CellAddress(r, valueColumn));
            if (aggregation != PivotAggregation.Count && !val.IsNumber) continue;

            if (!buckets.TryGetValue(rawKey, out var list))
            {
                list = [];
                buckets[rawKey] = list;
                keyOrder.Add(rawKey);
            }
            list.Add(val.IsNumber ? val.Number : 1.0);
        }

        var pivot = new SheetModel { Name = string.IsNullOrWhiteSpace(sheetName) ? $"Pivot ({groupHeader})" : sheetName };
        var cells = new List<KeyValuePair<CellAddress, string>>
        {
            new(new CellAddress(0, 0), groupHeader),
            new(new CellAddress(0, 1), $"{aggregation} of {valueHeader}"),
            new(new CellAddress(0, 2), "Rows")
        };
        var styles = new Dictionary<CellAddress, CellStyle>
        {
            [new CellAddress(0, 0)] = new(Bold: true, BorderStyle: "bottom"),
            [new CellAddress(0, 1)] = new(Bold: true, Alignment: "right", BorderStyle: "bottom"),
            [new CellAddress(0, 2)] = new(Bold: true, Alignment: "right", BorderStyle: "bottom")
        };

        for (var i = 0; i < keyOrder.Count; i++)
        {
            var key = keyOrder[i];
            var vals = buckets[key];
            var aggVal = aggregation switch
            {
                PivotAggregation.Average => vals.Average(),
                PivotAggregation.Count => vals.Count,
                PivotAggregation.Min => vals.Min(),
                PivotAggregation.Max => vals.Max(),
                _ => vals.Sum()
            };

            var row = i + 1;
            cells.Add(new(new CellAddress(row, 0), key));
            cells.Add(new(new CellAddress(row, 1), Math.Round(aggVal, 4).ToString("G15", CultureInfo.InvariantCulture)));
            cells.Add(new(new CellAddress(row, 2), vals.Count.ToString(CultureInfo.InvariantCulture)));
        }

        if (keyOrder.Count > 0)
        {
            var totalRow = keyOrder.Count + 1;
            cells.Add(new(new CellAddress(totalRow, 0), "Grand Total"));
            cells.Add(new(new CellAddress(totalRow, 1), string.Create(CultureInfo.InvariantCulture, $"=SUM(B2:B{totalRow})")));
            cells.Add(new(new CellAddress(totalRow, 2), string.Create(CultureInfo.InvariantCulture, $"=SUM(C2:C{totalRow})")));
            styles[new CellAddress(totalRow, 0)] = new(Bold: true, BorderStyle: "double");
            styles[new CellAddress(totalRow, 1)] = new(Bold: true, Alignment: "right", BorderStyle: "double");
            styles[new CellAddress(totalRow, 2)] = new(Bold: true, Alignment: "right", BorderStyle: "double");
        }

        pivot.LoadBulk(cells, styles);
        return pivot;
    }
}
