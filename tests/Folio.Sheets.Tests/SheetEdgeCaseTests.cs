using Folio.Core.Abstractions;
using Folio.Sheets.Core.Engine;
using Folio.Sheets.Core.IO;
using Folio.Sheets.Core.Models;
using Folio.Sheets.Core.Services;
using Xunit;

namespace Folio.Sheets.Tests;

public sealed class SheetEdgeCaseTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_sheets_edge_{Guid.NewGuid():N}");

    [Fact]
    public void ThreeNodeCycleSelfCycleAndDownstream_AllFlagAndRecover()
    {
        var sheet = new SheetModel();
        sheet.SetCell(P("A1"), "=B1+1");
        sheet.SetCell(P("B1"), "=C1+1");
        sheet.SetCell(P("C1"), "=A1+1");
        sheet.SetCell(P("D1"), "=A1+10");

        Assert.Equal("#CYCLE!", sheet.GetValue(P("A1")).FormatDisplay());
        Assert.Equal("#CYCLE!", sheet.GetValue(P("B1")).FormatDisplay());
        Assert.Equal("#CYCLE!", sheet.GetValue(P("C1")).FormatDisplay());
        Assert.Equal("#CYCLE!", sheet.GetValue(P("D1")).FormatDisplay());

        // Break cycle at C1
        sheet.SetCell(P("C1"), "5");
        Assert.Equal(5, sheet.GetValue(P("C1")).Number);
        Assert.Equal(6, sheet.GetValue(P("B1")).Number);
        Assert.Equal(7, sheet.GetValue(P("A1")).Number);
        Assert.Equal(17, sheet.GetValue(P("D1")).Number);

        // Self-cycle
        sheet.SetCell(P("E1"), "=E1");
        Assert.Equal("#CYCLE!", sheet.GetValue(P("E1")).FormatDisplay());
        sheet.SetCell(P("E1"), "99");
        Assert.Equal(99, sheet.GetValue(P("E1")).Number);
    }

    [Fact]
    public void ClearingCell_UpdatesPopulatedCountAndDependents()
    {
        var sheet = new SheetModel();
        sheet.SetCell(P("A1"), "10");
        sheet.SetCell(P("A2"), "20");
        sheet.SetCell(P("A3"), "=SUM(A1:A2)");
        Assert.Equal(3, sheet.PopulatedCellCount);
        Assert.Equal(30, sheet.GetValue(P("A3")).Number);

        sheet.SetCell(P("A1"), "");
        Assert.Equal(2, sheet.PopulatedCellCount);
        Assert.Equal(20, sheet.GetValue(P("A3")).Number);
    }

    [Fact]
    public void ParseErrorsAndErrorPropagation_DoNotThrow()
    {
        var sheet = new SheetModel();
        sheet.SetCell(P("A1"), "=1+");
        sheet.SetCell(P("A2"), "=\"unterminated");
        sheet.SetCell(P("A3"), "=UNKNOWN_IDENT");
        sheet.SetCell(P("A4"), "=10/0");
        sheet.SetCell(P("A5"), "=A4+5");
        sheet.SetCell(P("A6"), "=SQRT(-1)");

        Assert.Equal("#ERROR!", sheet.GetValue(P("A1")).FormatDisplay());
        Assert.Equal("#ERROR!", sheet.GetValue(P("A2")).FormatDisplay());
        Assert.Equal("#ERROR!", sheet.GetValue(P("A3")).FormatDisplay());
        Assert.Equal("#DIV/0!", sheet.GetValue(P("A4")).FormatDisplay());
        Assert.Equal("#DIV/0!", sheet.GetValue(P("A5")).FormatDisplay());
        Assert.Equal("#NUM!", sheet.GetValue(P("A6")).FormatDisplay());
    }

    [Fact]
    public void BooleansComparisonsAndExtraFunctions_WorkCorrectly()
    {
        var sheet = new SheetModel();
        sheet.SetCell(P("A1"), "=TRUE");
        sheet.SetCell(P("A2"), "=FALSE");
        sheet.SetCell(P("A3"), "=1=1");
        sheet.SetCell(P("A4"), "=1<>2");
        sheet.SetCell(P("A5"), "=2<3");
        sheet.SetCell(P("A6"), "=3<=3");
        sheet.SetCell(P("A7"), "=5>4");
        sheet.SetCell(P("A8"), "=5>=6");
        sheet.SetCell(P("A9"), "=IF(1>2, \"Yes\")");
        sheet.SetCell(P("A10"), "=LOWER(\"FOLIO\")");
        sheet.SetCell(P("A11"), "=AVERAGE(Z1:Z5)");
        sheet.SetCell(P("A12"), "=MIN(Z1:Z5)");
        sheet.SetCell(P("A13"), "=MAX(Z1:Z5)");

        Assert.True(sheet.GetValue(P("A1")).Boolean);
        Assert.False(sheet.GetValue(P("A2")).Boolean);
        Assert.True(sheet.GetValue(P("A3")).Boolean);
        Assert.True(sheet.GetValue(P("A4")).Boolean);
        Assert.True(sheet.GetValue(P("A5")).Boolean);
        Assert.True(sheet.GetValue(P("A6")).Boolean);
        Assert.True(sheet.GetValue(P("A7")).Boolean);
        Assert.False(sheet.GetValue(P("A8")).Boolean);
        Assert.False(sheet.GetValue(P("A9")).Boolean);
        Assert.Equal("folio", sheet.GetValue(P("A10")).Text);
        Assert.Equal("#DIV/0!", sheet.GetValue(P("A11")).FormatDisplay());
        Assert.Equal(0, sheet.GetValue(P("A12")).Number);
        Assert.Equal(0, sheet.GetValue(P("A13")).Number);

        // COUNT vs COUNTA
        sheet.SetCell(P("B1"), "10");
        sheet.SetCell(P("B2"), "hello");
        sheet.SetCell(P("B3"), "20");
        sheet.SetCell(P("B4"), "=COUNT(B1:B3)");
        sheet.SetCell(P("B5"), "=COUNTA(B1:B3)");
        Assert.Equal(2, sheet.GetValue(P("B4")).Number);
        Assert.Equal(3, sheet.GetValue(P("B5")).Number);
    }

    [Fact]
    public void Large500CellDependencyChain_RecalculatesAccurately()
    {
        var sheet = new SheetModel();
        var bulk = new List<KeyValuePair<CellAddress, string>> { new(new CellAddress(0, 0), "1") };
        for (var r = 1; r < 500; r++)
            bulk.Add(new(new CellAddress(r, 0), $"=A{r}+1"));

        sheet.LoadBulk(bulk);
        Assert.Equal(500, sheet.GetValue(new CellAddress(499, 0)).Number);

        sheet.SetCell(new CellAddress(0, 0), "10");
        Assert.Equal(509, sheet.GetValue(new CellAddress(499, 0)).Number);
    }

    [Fact]
    public async Task CsvNewlinesAndSessionSaveAndMultiPagePdf_Work()
    {
        Directory.CreateDirectory(_tempDir);
        var csvWithNewline = "\"Line1\r\nLine2\",42\r\n\"A\"\"B\",99\r\n";
        var rows = SheetSerializer.ParseCsv(csvWithNewline);
        Assert.Equal(2, rows.Count);
        Assert.Equal("Line1\r\nLine2", rows[0][0]);
        Assert.Equal("A\"B", rows[1][0]);

        var session = SheetDocumentModule.CreateNew();
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SaveAsync());

        var fsheetPath = Path.Combine(_tempDir, "saved.fsheet");
        for (var r = 0; r < 65; r++)
            session.SetCell(new CellAddress(r, 0), $"Row {r + 1}");

        await session.SaveAsAsync(fsheetPath);
        Assert.False(session.IsDirty);
        Assert.Equal("saved.fsheet", session.Title);

        session.SetCell(new CellAddress(0, 1), "updated");
        await session.SaveAsync();
        Assert.False(session.IsDirty);

        var pdfPath = Path.Combine(_tempDir, "multipage.pdf");
        var converter = new SheetToPdfConverter(".fsheet");
        await converter.ConvertAsync(new ConversionRequest(fsheetPath, pdfPath, ".fsheet", ".pdf"));
        Assert.True(File.Exists(pdfPath));
        Assert.True(new FileInfo(pdfPath).Length > 1000);
    }

    private static CellAddress P(string a1)
    {
        Assert.True(CellAddress.TryParse(a1, out var addr));
        return addr;
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
