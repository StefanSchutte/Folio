using Folio.Sheets.Core.Engine;
using Folio.Sheets.Core.Models;
using Xunit;

namespace Folio.Sheets.Tests;

public sealed class SheetsAuditRegressionTests
{
    [Fact]
    public void FormulaEngine_SupportsAbsoluteRefsConcatAndScientificNotation()
    {
        var sheet = new SheetModel();
        sheet.SetCell(new CellAddress(0, 0), "10");
        sheet.SetCell(new CellAddress(0, 1), "=$A$1*1e2");
        sheet.SetCell(new CellAddress(0, 2), "=\"Total: \" & $A$1");

        Assert.Equal(1000.0, sheet.GetValue(new CellAddress(0, 1)).Number, 6);
        Assert.Equal("Total: 10", sheet.GetValue(new CellAddress(0, 2)).FormatDisplay());
    }

    [Fact]
    public void FormulaEngine_ExcelComparisonAndCountIfAndModSemantics()
    {
        var sheet = new SheetModel();
        sheet.SetCell(new CellAddress(0, 0), "0");
        sheet.SetCell(new CellAddress(0, 1), "=A1=\"\"");
        sheet.SetCell(new CellAddress(0, 2), "=0=FALSE");
        sheet.SetCell(new CellAddress(0, 3), "=\"1\"=1");
        sheet.SetCell(new CellAddress(0, 4), "=B2=\"\""); // B2 is genuinely empty
        sheet.SetCell(new CellAddress(0, 5), "=MOD(-3,2)");
        sheet.SetCell(new CellAddress(0, 6), "=COUNTIF(A1:A5,\">=0\")"); // Only A1 (0) is numeric; A2:A5 are empty

        Assert.False(sheet.GetValue(new CellAddress(0, 1)).Boolean);
        Assert.False(sheet.GetValue(new CellAddress(0, 2)).Boolean);
        Assert.False(sheet.GetValue(new CellAddress(0, 3)).Boolean);
        Assert.True(sheet.GetValue(new CellAddress(0, 4)).Boolean);
        Assert.Equal(1.0, sheet.GetValue(new CellAddress(0, 5)).Number, 6);
        Assert.Equal(1.0, sheet.GetValue(new CellAddress(0, 6)).Number, 6);
    }

    [Fact]
    public void InsertRow_ShiftsFormulaReferencesAndMixedTypeSortIsTransitive()
    {
        var sheet = new SheetModel();
        sheet.SetCell(new CellAddress(0, 0), "Header");
        sheet.SetCell(new CellAddress(1, 0), "2");
        sheet.SetCell(new CellAddress(2, 0), "15");
        sheet.SetCell(new CellAddress(3, 0), "alpha");
        sheet.SetCell(new CellAddress(4, 0), "10");

        sheet.SortByColumn(0, ascending: true, skipHeaderRow: true);
        Assert.Equal(2.0, sheet.GetValue(new CellAddress(1, 0)).Number);
        Assert.Equal(10.0, sheet.GetValue(new CellAddress(2, 0)).Number);
        Assert.Equal(15.0, sheet.GetValue(new CellAddress(3, 0)).Number);
        Assert.Equal("alpha", sheet.GetValue(new CellAddress(4, 0)).FormatDisplay());

        var refSheet = new SheetModel();
        refSheet.SetCell(new CellAddress(0, 0), "5");
        refSheet.SetCell(new CellAddress(1, 0), "=A1*3");
        refSheet.InsertRow(0);
        Assert.Equal("=A2*3", refSheet.GetRaw(new CellAddress(2, 0)));
        Assert.Equal(15.0, refSheet.GetValue(new CellAddress(2, 0)).Number);
    }
}
