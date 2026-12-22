using Folio.Sheets.Core.Engine;
using Folio.Sheets.Core.Formula;
using Folio.Sheets.Core.IO;
using Folio.Sheets.Core.Models;
using Xunit;

namespace Folio.Sheets.Tests;

public sealed class SheetsV6PowerPackTests
{
    [Fact]
    public void BordersMergedRangesAndDataValidation_RoundTripInXlsx()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"folio_sheets6_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var sheet = new SheetModel { Name = "Report" };
            sheet.SetCell(new CellAddress(0, 0), "Quarterly Summary");
            sheet.SetStyle(new CellAddress(0, 0), new CellStyle(Bold: true, BorderStyle: "double"));
            sheet.MergeRange(new CellRange(new CellAddress(0, 0), new CellAddress(0, 2)));
            sheet.SetDataValidation(new CellRange(new CellAddress(1, 1), new CellAddress(3, 1)), ["Open", "Closed", "Pending"]);

            var xlsxPath = Path.Combine(dir, "report.xlsx");
            SheetSerializer.Save(sheet, xlsxPath);

            var loaded = SheetSerializer.Load(xlsxPath);
            Assert.Equal("double", loaded.GetStyle(new CellAddress(0, 0)).BorderStyle);
            Assert.Single(loaded.MergedRanges);
            Assert.True(loaded.TryGetMergedRange(new CellAddress(0, 1), out var mr));
            Assert.Equal(new CellAddress(0, 0), mr.Start);
            var opts = loaded.GetValidationOptions(new CellAddress(2, 1));
            Assert.NotNull(opts);
            Assert.Contains("Closed", opts);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void PivotSummaryEngine_AndFormulaCatalog_WorkAccurately()
    {
        var src = new SheetModel { Name = "Sales" };
        src.SetCell(new CellAddress(0, 0), "Region");
        src.SetCell(new CellAddress(0, 1), "Revenue");
        src.SetCell(new CellAddress(1, 0), "North"); src.SetCell(new CellAddress(1, 1), "100");
        src.SetCell(new CellAddress(2, 0), "South"); src.SetCell(new CellAddress(2, 1), "250");
        src.SetCell(new CellAddress(3, 0), "North"); src.SetCell(new CellAddress(3, 1), "150");

        var pivot = PivotSummaryEngine.BuildPivot(src, groupByColumn: 0, valueColumn: 1, PivotAggregation.Sum);
        Assert.Equal("North", pivot.GetFormattedValue(new CellAddress(1, 0)));
        Assert.Equal(250.0, pivot.GetValue(new CellAddress(1, 1)).Number);
        Assert.Equal(500.0, pivot.GetValue(new CellAddress(3, 1)).Number); // Grand Total formula

        var matches = FormulaCatalog.MatchPrefix("SUM");
        Assert.Contains(matches, m => m.Name == "SUM");
        Assert.Contains(matches, m => m.Name == "SUMIF");
    }
}
