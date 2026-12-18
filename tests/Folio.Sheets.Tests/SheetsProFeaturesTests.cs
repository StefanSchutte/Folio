using Folio.Sheets.Core.Engine;
using Folio.Sheets.Core.Models;
using Folio.Sheets.Core.Services;
using Xunit;

namespace Folio.Sheets.Tests;

public sealed class SheetsProFeaturesTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_sheetspro_{Guid.NewGuid():N}");

    [Fact]
    public void ExpandedFormulas_EvaluateMathStatsLogicTextAndConditionals()
    {
        var sheet = new SheetModel();
        sheet.SetCell(new CellAddress(0, 0), "10");   // A1
        sheet.SetCell(new CellAddress(1, 0), "20");   // A2
        sheet.SetCell(new CellAddress(2, 0), "30");   // A3
        sheet.SetCell(new CellAddress(3, 0), "40");   // A4

        sheet.SetCell(new CellAddress(0, 1), "=IFERROR(1/0, 99)");
        sheet.SetCell(new CellAddress(1, 1), "=MEDIAN(A1:A4)");
        sheet.SetCell(new CellAddress(2, 1), "=LARGE(A1:A4, 2)");
        sheet.SetCell(new CellAddress(3, 1), "=SMALL(A1:A4, 2)");
        sheet.SetCell(new CellAddress(4, 1), "=COUNTIF(A1:A4, \">15\")");
        sheet.SetCell(new CellAddress(5, 1), "=SUMIF(A1:A4, \">=20\")");
        sheet.SetCell(new CellAddress(6, 1), "=AVERAGEIF(A1:A4, \"<30\")");

        Assert.Equal(99, sheet.GetValue(new CellAddress(0, 1)).Number);
        Assert.Equal(25, sheet.GetValue(new CellAddress(1, 1)).Number);
        Assert.Equal(30, sheet.GetValue(new CellAddress(2, 1)).Number);
        Assert.Equal(20, sheet.GetValue(new CellAddress(3, 1)).Number);
        Assert.Equal(3, sheet.GetValue(new CellAddress(4, 1)).Number);
        Assert.Equal(90, sheet.GetValue(new CellAddress(5, 1)).Number);
        Assert.Equal(15, sheet.GetValue(new CellAddress(6, 1)).Number);

        sheet.SetCell(new CellAddress(0, 2), "=AND(1<2, 3>1)");
        sheet.SetCell(new CellAddress(1, 2), "=OR(1>2, 3>1)");
        sheet.SetCell(new CellAddress(2, 2), "=NOT(FALSE)");
        sheet.SetCell(new CellAddress(3, 2), "=POWER(2, 5)");
        sheet.SetCell(new CellAddress(4, 2), "=MOD(17, 5)");
        sheet.SetCell(new CellAddress(5, 2), "=FLOOR(3.9, 1)");
        sheet.SetCell(new CellAddress(6, 2), "=CEILING(3.1, 1)");
        sheet.SetCell(new CellAddress(7, 2), "=ROUND(PI(), 2)");

        Assert.True(sheet.GetValue(new CellAddress(0, 2)).Boolean);
        Assert.True(sheet.GetValue(new CellAddress(1, 2)).Boolean);
        Assert.True(sheet.GetValue(new CellAddress(2, 2)).Boolean);
        Assert.Equal(32, sheet.GetValue(new CellAddress(3, 2)).Number);
        Assert.Equal(2, sheet.GetValue(new CellAddress(4, 2)).Number);
        Assert.Equal(3, sheet.GetValue(new CellAddress(5, 2)).Number);
        Assert.Equal(4, sheet.GetValue(new CellAddress(6, 2)).Number);
        Assert.Equal(3.14, sheet.GetValue(new CellAddress(7, 2)).Number);

        sheet.SetCell(new CellAddress(0, 3), "=TRIM(\"  folio   suite \")");
        sheet.SetCell(new CellAddress(1, 3), "=PROPER(\"hello world\")");
        sheet.SetCell(new CellAddress(2, 3), "=LEFT(\"Folio\", 3)");
        sheet.SetCell(new CellAddress(3, 3), "=RIGHT(\"Folio\", 2)");
        sheet.SetCell(new CellAddress(4, 3), "=MID(\"Folio\", 2, 3)");
        sheet.SetCell(new CellAddress(5, 3), "=SUBSTITUTE(\"a-b-c\", \"-\", \":\")");
        sheet.SetCell(new CellAddress(6, 3), "=FIND(\"li\", \"Folio\")");

        Assert.Equal("folio   suite", sheet.GetValue(new CellAddress(0, 3)).Text?.Replace("  ", "  ", StringComparison.Ordinal));
        Assert.Equal("Hello World", sheet.GetValue(new CellAddress(1, 3)).Text);
        Assert.Equal("Fol", sheet.GetValue(new CellAddress(2, 3)).Text);
        Assert.Equal("io", sheet.GetValue(new CellAddress(3, 3)).Text);
        Assert.Equal("oli", sheet.GetValue(new CellAddress(4, 3)).Text);
        Assert.Equal("a:b:c", sheet.GetValue(new CellAddress(5, 3)).Text);
        Assert.Equal(3, sheet.GetValue(new CellAddress(6, 3)).Number);
    }

    [Fact]
    public void StylesFormattingAndSorting_WorkCorrectly()
    {
        var sheet = new SheetModel();
        sheet.SetCell(new CellAddress(0, 0), "Name");
        sheet.SetCell(new CellAddress(1, 0), "Charlie");
        sheet.SetCell(new CellAddress(2, 0), "Alice");
        sheet.SetCell(new CellAddress(3, 0), "Bob");

        sheet.SortByColumn(0, ascending: true);
        Assert.Equal("Name", sheet.GetRaw(new CellAddress(0, 0)));
        Assert.Equal("Alice", sheet.GetRaw(new CellAddress(1, 0)));
        Assert.Equal("Bob", sheet.GetRaw(new CellAddress(2, 0)));
        Assert.Equal("Charlie", sheet.GetRaw(new CellAddress(3, 0)));

        Assert.Equal("$1,234.50", CellValue.FromNumber(1234.5).FormatDisplay("currency"));
        Assert.Equal("25.0%", CellValue.FromNumber(0.25).FormatDisplay("percent"));
        Assert.Equal("12.30", CellValue.FromNumber(12.3).FormatDisplay("decimal"));
        Assert.Equal("1,000", CellValue.FromNumber(1000).FormatDisplay("comma"));
    }

    [Fact]
    public async Task MultiSheetAndXlsxRoundTrip_PreserveFormulasAndStyles()
    {
        Directory.CreateDirectory(_tempDir);
        var xlsxPath = Path.Combine(_tempDir, "workbook.xlsx");

        await using (var session = SheetDocumentModule.CreateNew(withSampleBudget: false))
        {
            session.SetCell(new CellAddress(0, 0), "Total");
            session.SetCell(new CellAddress(0, 1), "=10+25");
            session.UpdateStyle([new CellAddress(0, 0)], s => s with { Bold = true, Alignment = "right" });
            session.UpdateStyle([new CellAddress(0, 1)], s => s with { NumberFormat = "currency" });

            session.AddSheet();
            Assert.Equal(2, session.Sheets.Count);
            session.SetCell(new CellAddress(0, 0), "SecondTab");

            session.SetActiveSheet(0);
            Assert.Equal("Total", session.Model.GetRaw(new CellAddress(0, 0)));

            await session.SaveAsAsync(xlsxPath);
            Assert.True(File.Exists(xlsxPath));
            Assert.False(session.IsDirty);

            var printable = await session.PrepareForPrintAsync();
            Assert.NotNull(printable);
            Assert.True(printable!.DeleteAfterPrint);
            File.Delete(printable.PdfFilePath);
        }

        var module = new SheetDocumentModule();
        await using var reopened = (SheetDocumentSession)await module.OpenAsync(xlsxPath);
        Assert.Equal(2, reopened.Sheets.Count);
        Assert.Equal("=10+25", reopened.Sheets[0].GetRaw(new CellAddress(0, 1)));
        Assert.Equal(35, reopened.Sheets[0].GetValue(new CellAddress(0, 1)).Number);
        Assert.True(reopened.Sheets[0].GetStyle(new CellAddress(0, 0)).Bold);
        Assert.Equal("SecondTab", reopened.Sheets[1].GetRaw(new CellAddress(0, 0)));
    }

    [Fact]
    public async Task XlsxSave_SanitizesIllegalAndLongSheetNames()
    {
        Directory.CreateDirectory(_tempDir);
        var xlsxPath = Path.Combine(_tempDir, "weird_names.xlsx");

        await using (var session = SheetDocumentModule.CreateNew(withSampleBudget: false))
        {
            session.Sheets[0].Name = "Q1: Plan/Actual? [2026]*\\";
            session.AddSheet();
            session.Sheets[1].Name = "A_Very_Long_Worksheet_Name_Exceeding_Thirty_One_Characters_One";
            session.AddSheet();
            session.Sheets[2].Name = "A_Very_Long_Worksheet_Name_Exceeding_Thirty_One_Characters_Two";
            await session.SaveAsAsync(xlsxPath);
        }

        var module = new SheetDocumentModule();
        await using var reopened = (SheetDocumentSession)await module.OpenAsync(xlsxPath);
        Assert.Equal(3, reopened.Sheets.Count);
        Assert.All(reopened.Sheets, s => Assert.True(s.Name.Length <= 31));
    }

    [Fact]
    public async Task LookupFormulasAndUndoableRowColAndStyleOps_Work()
    {
        await using var session = SheetDocumentModule.CreateNew(withSampleBudget: false);
        session.SetCell(new CellAddress(0, 0), "SKU");
        session.SetCell(new CellAddress(0, 1), "Price");
        session.SetCell(new CellAddress(1, 0), "A10");
        session.SetCell(new CellAddress(1, 1), "25");
        session.SetCell(new CellAddress(2, 0), "B20");
        session.SetCell(new CellAddress(2, 1), "40");

        session.SetCell(new CellAddress(4, 0), "=VLOOKUP(\"B20\", A2:B3, 2, FALSE)");
        session.SetCell(new CellAddress(4, 1), "=MATCH(\"B20\", A2:A3, 0)");
        session.SetCell(new CellAddress(4, 2), "=INDEX(A2:B3, 1, 2)");
        session.SetCell(new CellAddress(4, 3), "=DATE(2026, 12, 18)");

        Assert.Equal(40, session.Model.GetValue(new CellAddress(4, 0)).Number);
        Assert.Equal(2, session.Model.GetValue(new CellAddress(4, 1)).Number);
        Assert.Equal(25, session.Model.GetValue(new CellAddress(4, 2)).Number);
        Assert.Equal("2026-12-18", session.Model.GetValue(new CellAddress(4, 3)).Text);

        // Undoable InsertRow & UpdateStyle
        session.InsertRow(1);
        Assert.Equal("", session.Model.GetRaw(new CellAddress(1, 0)));
        Assert.Equal("A10", session.Model.GetRaw(new CellAddress(2, 0)));
        Assert.True(session.Undo());
        Assert.Equal("A10", session.Model.GetRaw(new CellAddress(1, 0)));

        session.UpdateStyle([new CellAddress(0, 0)], s => s with { Bold = true, FillColorHex = "#2563EB" });
        Assert.True(session.Model.GetStyle(new CellAddress(0, 0)).Bold);
        Assert.True(session.Undo());
        Assert.False(session.Model.GetStyle(new CellAddress(0, 0)).Bold);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
