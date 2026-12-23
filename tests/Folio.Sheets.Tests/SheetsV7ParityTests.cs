using Folio.Sheets.Core.Engine;
using Folio.Sheets.Core.Formula;
using Folio.Sheets.Core.IO;
using Folio.Sheets.Core.Models;
using Folio.Sheets.Core.Services;
using Xunit;

namespace Folio.Sheets.Tests;

public sealed class SheetsV7ParityTests
{
    [Fact]
    public void PowerFormulas_XLookup_SumIfs_CountIfs_Ifs_Switch_Dates_Stats_Work()
    {
        var sheet = new SheetModel { Name = "Data" };
        sheet.LoadBulk(new Dictionary<CellAddress, string>
        {
            [new(0, 0)] = "Dept", [new(0, 1)] = "Region", [new(0, 2)] = "Sales",
            [new(1, 0)] = "Eng",  [new(1, 1)] = "US",     [new(1, 2)] = "100",
            [new(2, 0)] = "Eng",  [new(2, 1)] = "EU",     [new(2, 2)] = "250",
            [new(3, 0)] = "Ops",  [new(3, 1)] = "US",     [new(3, 2)] = "150",
            [new(4, 0)] = "Eng",  [new(4, 1)] = "US",     [new(4, 2)] = "300",

            [new(6, 0)] = "=XLOOKUP(\"Ops\", A2:A5, C2:C5, \"Missing\")",
            [new(6, 1)] = "=XLOOKUP(\"Nope\", A2:A5, C2:C5, \"Fallback\")",
            [new(6, 2)] = "=SUMIFS(C2:C5, A2:A5, \"Eng\", B2:B5, \"US\")",
            [new(6, 3)] = "=COUNTIFS(A2:A5, \"Eng\", B2:B5, \"US\")",
            [new(6, 4)] = "=AVERAGEIFS(C2:C5, A2:A5, \"Eng\", B2:B5, \"US\")",
            [new(7, 0)] = "=IFS(1>2, \"A\", 5>3, \"B\")",
            [new(7, 1)] = "=SWITCH(\"EU\", \"US\", 1, \"EU\", 2, 9)",
            [new(7, 2)] = "=ROUNDUP(3.141, 1)",
            [new(7, 3)] = "=ROUNDDOWN(3.99, 1)",
            [new(7, 4)] = "=RANK(250, C2:C5)",
            [new(8, 0)] = "=YEAR(\"2026-08-15\")",
            [new(8, 1)] = "=MONTH(\"2026-08-15\")",
            [new(8, 2)] = "=DAY(\"2026-08-15\")",
            [new(8, 3)] = "=EOMONTH(\"2026-02-10\", 0)",
            [new(8, 4)] = "=DATEDIF(\"2026-01-01\", \"2026-03-01\", \"M\")",
            [new(9, 0)] = "=TEXTJOIN(\"-\", TRUE, A2:A4)",
            [new(9, 1)] = "=VALUE(\"$1,250.50\")",
            [new(9, 2)] = "=UNIQUE(A2:A5)"
        });

        Assert.Equal(150, sheet.GetValue(new(6, 0)).Number);
        Assert.Equal("Fallback", sheet.GetValue(new(6, 1)).Text);
        Assert.Equal(400, sheet.GetValue(new(6, 2)).Number);
        Assert.Equal(2, sheet.GetValue(new(6, 3)).Number);
        Assert.Equal(200, sheet.GetValue(new(6, 4)).Number);
        Assert.Equal("B", sheet.GetValue(new(7, 0)).Text);
        Assert.Equal(2, sheet.GetValue(new(7, 1)).Number);
        Assert.Equal(3.2, sheet.GetValue(new(7, 2)).Number, 6);
        Assert.Equal(3.9, sheet.GetValue(new(7, 3)).Number, 6);
        Assert.Equal(2, sheet.GetValue(new(7, 4)).Number);
        Assert.Equal(2026, sheet.GetValue(new(8, 0)).Number);
        Assert.Equal(8, sheet.GetValue(new(8, 1)).Number);
        Assert.Equal(15, sheet.GetValue(new(8, 2)).Number);
        Assert.Equal("2026-02-28", sheet.GetValue(new(8, 3)).Text);
        Assert.Equal(2, sheet.GetValue(new(8, 4)).Number);
        Assert.Equal("Eng-Eng-Ops", sheet.GetValue(new(9, 0)).Text);
        Assert.Equal(1250.5, sheet.GetValue(new(9, 1)).Number, 6);
        Assert.Equal("Eng, Ops", sheet.GetValue(new(9, 2)).Text);
        Assert.True(FormulaCatalog.All.Count >= 65);
    }

    [Fact]
    public void AutoFill_HandlesSeries_Months_AndAbsoluteFormulaLocks()
    {
        var sheet = new SheetModel();
        sheet.SetCell(new(0, 0), "10");
        sheet.SetCell(new(1, 0), "20");
        sheet.SetCell(new(0, 1), "Jan");
        sheet.SetCell(new(1, 1), "Feb");
        sheet.SetCell(new(0, 2), "=$A$1+A1");

        var numFill = SheetDataTools.ComputeAutoFill(sheet, new(new(0, 0), new(1, 0)), new(new(0, 0), new(3, 0)));
        Assert.Equal("30", numFill[new(2, 0)]);
        Assert.Equal("40", numFill[new(3, 0)]);

        var monFill = SheetDataTools.ComputeAutoFill(sheet, new(new(0, 1), new(1, 1)), new(new(0, 1), new(3, 1)));
        Assert.Equal("Mar", monFill[new(2, 1)]);
        Assert.Equal("Apr", monFill[new(3, 1)]);

        var fFill = SheetDataTools.ComputeAutoFill(sheet, new(new(0, 2), new(0, 2)), new(new(0, 2), new(2, 2)));
        Assert.Equal("=$A$1+A2", fFill[new(1, 2)]);
        Assert.Equal("=$A$1+A3", fFill[new(2, 2)]);
    }

    [Fact]
    public void FlashFill_RemoveDuplicates_TextToColumns_AndDataCleaner_Work()
    {
        var sheet = new SheetModel();
        sheet.LoadBulk(new Dictionary<CellAddress, string>
        {
            [new(0, 0)] = "FullName",   [new(0, 1)] = "First",
            [new(1, 0)] = "Ada Lovelace", [new(1, 1)] = "Ada",
            [new(2, 0)] = "Alan Turing",
            [new(3, 0)] = "Grace Hopper"
        });

        var ff = SheetDataTools.ComputeFlashFill(sheet, targetCol: 1, startRow: 1, maxRow: 3);
        Assert.Equal("Alan", ff[new(2, 1)]);
        Assert.Equal("Grace", ff[new(3, 1)]);

        // Deduplicate
        var dupSheet = new SheetModel();
        dupSheet.LoadBulk(new Dictionary<CellAddress, string>
        {
            [new(0, 0)] = "Email",
            [new(1, 0)] = "a@x.com",
            [new(2, 0)] = "b@x.com",
            [new(3, 0)] = "a@x.com"
        });
        var removed = SheetDataTools.RemoveDuplicates(dupSheet, keyColumn: 0, hasHeader: true);
        Assert.Equal(1, removed);
        Assert.Equal(3, dupSheet.PopulatedCellCount);

        // Text to columns
        var splitSheet = new SheetModel();
        splitSheet.SetCell(new(0, 0), "Red,Green,Blue");
        var split = SheetDataTools.ComputeTextToColumns(splitSheet, 0, ",", 0, 0);
        Assert.Equal("Red", split[new(0, 0)]);
        Assert.Equal("Green", split[new(0, 1)]);
        Assert.Equal("Blue", split[new(0, 2)]);
    }

    [Fact]
    public void Session_CrossSheetAutoRecalc_FsheetFullRoundTrip_AndWidePdfExport()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"folio_sheets7_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var s1 = new SheetModel { Name = "Inputs" };
            s1.SetCell(new(0, 0), "100");
            // Populate 12 columns (> 10 cols!) to verify multi-strip wide PDF export
            for (var c = 0; c < 12; c++)
                s1.SetCell(new(1, c), (c + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));

            var s2 = new SheetModel { Name = "Summary" };
            s2.SetCell(new(0, 0), "=Inputs!A1*2");

            var session = new SheetDocumentSession([s1, s2]);
            Assert.Equal(200, session.Sheets[1].GetValue(new(0, 0)).Number);

            // Editing Sheet 1 must automatically recalculate Sheet 2!
            session.SetCell(new(0, 0), "250");
            Assert.Equal(500, session.Sheets[1].GetValue(new(0, 0)).Number);

            // Rename, duplicate, conditional format & merge undoable + persisted in .fsheet
            session.MergeRange(new(new(3, 0), new(3, 2)));
            session.AddConditionalFormat(new ConditionalFormatRule(new(new(1, 0), new(1, 11)), ConditionalFormatKind.GreaterThan, 5, "#10B981"));
            session.RenameActiveSheet("RawInputs");

            var fsheetPath = Path.Combine(dir, "wb.fsheet");
            SheetSerializer.SaveWorkbook(session.Sheets, fsheetPath);
            var reloaded = SheetSerializer.LoadWorkbook(fsheetPath);
            Assert.Equal("RawInputs", reloaded[0].Name);
            Assert.Single(reloaded[0].MergedRanges);
            Assert.Single(reloaded[0].ConditionalFormats);

            var pdfPath = Path.Combine(dir, "wide.pdf");
            SheetToPdfConverter.ExportModelToPdf(reloaded[0], pdfPath);
            Assert.True(new FileInfo(pdfPath).Length > 1000);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
