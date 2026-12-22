using Folio.Sheets.Core.Engine;
using Folio.Sheets.Core.Models;
using Folio.Sheets.Core.Services;
using Xunit;

namespace Folio.Sheets.Tests;

public sealed class SheetsV5ProFeaturesTests
{
    [Fact]
    public void CrossSheetFormulas_SingleCellAndQuotedRange_EvaluateAccurately()
    {
        var summary = new SheetModel { Name = "Summary" };
        var budget = new SheetModel { Name = "Q1 Budget" };
        var session = new SheetDocumentSession([summary, budget]);

        session.SetActiveSheet(1);
        session.SetCell(new CellAddress(0, 0), "100");
        session.SetCell(new CellAddress(1, 0), "250");
        session.SetCell(new CellAddress(2, 0), "150");

        session.SetActiveSheet(0);
        session.SetCell(new CellAddress(0, 0), "='Q1 Budget'!A1");
        session.SetCell(new CellAddress(1, 0), "=SUM('Q1 Budget'!A1:A3)");

        Assert.Equal(100.0, session.Model.GetValue(new CellAddress(0, 0)).Number);
        Assert.Equal(500.0, session.Model.GetValue(new CellAddress(1, 0)).Number);
    }

    [Fact]
    public void ConditionalFormatRule_MatchesCellsInsideRangeOnly()
    {
        var rule = new ConditionalFormatRule(
            new CellRange(new CellAddress(1, 1), new CellAddress(3, 2)),
            ConditionalFormatKind.LessThan,
            0.0,
            "#3B1820",
            "#FCA5A5");

        Assert.True(rule.Contains(new CellAddress(2, 1)));
        Assert.False(rule.Contains(new CellAddress(0, 1)));
        Assert.False(rule.Contains(new CellAddress(2, 3)));
    }
}
