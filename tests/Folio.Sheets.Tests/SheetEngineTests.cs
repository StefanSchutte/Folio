using Folio.Sheets.Core.Engine;
using Folio.Sheets.Core.IO;
using Folio.Sheets.Core.Models;
using Folio.Sheets.Core.Services;
using Xunit;

namespace Folio.Sheets.Tests;

public sealed class SheetEngineTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_sheets_{Guid.NewGuid():N}");

    [Fact]
    public void CellAddress_RoundTripsSingleAndMultiLetterColumns()
    {
        Assert.True(CellAddress.TryParse("A1", out var a1));
        Assert.Equal(new CellAddress(0, 0), a1);
        Assert.Equal("A1", a1.ToA1());

        Assert.True(CellAddress.TryParse("aa12", out var aa12));
        Assert.Equal(new CellAddress(11, 26), aa12);
        Assert.Equal("AA12", aa12.ToA1());

        Assert.False(CellAddress.TryParse("123", out _));
        Assert.False(CellAddress.TryParse("A0", out _));
    }

    [Theory]
    [InlineData("=2+3*4", 14)]
    [InlineData("=(2+3)*4", 20)]
    [InlineData("=2^3^2", 512)]
    [InlineData("=-5+12/3", -1)]
    [InlineData("=ROUND(10/3, 2)", 3.33)]
    [InlineData("=ABS(-42)+SQRT(16)", 46)]
    public void Formula_RespectsOperatorPrecedenceAndMathFunctions(string formula, double expected)
    {
        var sheet = new SheetModel();
        sheet.SetCell(new CellAddress(0, 0), formula);
        var val = sheet.GetValue(new CellAddress(0, 0));
        Assert.True(val.IsNumber);
        Assert.Equal(expected, val.Number, precision: 6);
    }

    [Fact]
    public void Formula_EvaluatesAggregatesIfTextAndErrors()
    {
        var sheet = SampleBudgetFactory.Create();

        // B8 = SUM(B2:B6) = 1200+450+300+280+90 = 2320
        Assert.Equal(2320, sheet.GetValue(Parse("B8")).Number);
        // C8 = SUM(C2:C6) = 1080+520+240+265+90 = 2195
        Assert.Equal(2195, sheet.GetValue(Parse("C8")).Number);
        // D8 = 125
        Assert.Equal(125, sheet.GetValue(Parse("D8")).Number);
        // E2 = IF(D2>=0,"Under","Over") -> Under; E3 -> Over
        Assert.Equal("Under", sheet.GetValue(Parse("E2")).Text);
        Assert.Equal("Over", sheet.GetValue(Parse("E3")).Text);
        Assert.Equal("On Track", sheet.GetValue(Parse("E8")).Text);

        // Division by zero & unknown function
        sheet.SetCell(Parse("F1"), "=10/0");
        Assert.Equal("#DIV/0!", sheet.GetValue(Parse("F1")).FormatDisplay());

        sheet.SetCell(Parse("F2"), "=NOPE(1)");
        Assert.Equal("#NAME?", sheet.GetValue(Parse("F2")).FormatDisplay());

        // Text helpers
        sheet.SetCell(Parse("F3"), "=CONCAT(UPPER(\"hi\"),\"!\",LEN(\"abc\"))");
        Assert.Equal("HI!3", sheet.GetValue(Parse("F3")).Text);
    }

    [Fact]
    public void DependencyGraph_RecalculatesDiamondInTopologicalOrder()
    {
        var sheet = new SheetModel();
        sheet.SetCell(Parse("A1"), "10");
        sheet.SetCell(Parse("B1"), "=A1*2");
        sheet.SetCell(Parse("C1"), "=A1*3");
        sheet.SetCell(Parse("D1"), "=B1+C1");
        Assert.Equal(50, sheet.GetValue(Parse("D1")).Number);

        // Updating A1 cascades through B1 and C1 into D1
        sheet.SetCell(Parse("A1"), "4");
        Assert.Equal(8, sheet.GetValue(Parse("B1")).Number);
        Assert.Equal(12, sheet.GetValue(Parse("C1")).Number);
        Assert.Equal(20, sheet.GetValue(Parse("D1")).Number);
    }

    [Fact]
    public void DependencyGraph_DetectsCyclesAndRecoversWhenBroken()
    {
        var sheet = new SheetModel();
        sheet.SetCell(Parse("A1"), "=B1+1");
        sheet.SetCell(Parse("B1"), "=A1+1");

        Assert.Equal("#CYCLE!", sheet.GetValue(Parse("A1")).FormatDisplay());
        Assert.Equal("#CYCLE!", sheet.GetValue(Parse("B1")).FormatDisplay());

        // Break the cycle
        sheet.SetCell(Parse("B1"), "10");
        Assert.Equal(10, sheet.GetValue(Parse("B1")).Number);
        Assert.Equal(11, sheet.GetValue(Parse("A1")).Number);
    }

    [Fact]
    public void Session_UndoRedo_AndDirtyTrackingWork()
    {
        var session = SheetDocumentModule.CreateNew();
        Assert.False(session.IsDirty);

        session.SetCell(Parse("A1"), "100");
        session.SetCell(Parse("A2"), "=A1*2");
        Assert.True(session.IsDirty);
        Assert.Equal(200, session.Model.GetValue(Parse("A2")).Number);

        Assert.True(session.Undo());
        Assert.Equal(CellValueKind.Empty, session.Model.GetValue(Parse("A2")).Kind);

        Assert.True(session.Undo());
        Assert.False(session.IsDirty);

        Assert.True(session.Redo());
        Assert.True(session.Redo());
        Assert.Equal(200, session.Model.GetValue(Parse("A2")).Number);
    }

    [Fact]
    public void Serializer_RoundTripsCsvAndFsheetWithFormulas()
    {
        Directory.CreateDirectory(_tempDir);
        var model = new SheetModel { Name = "Sales" };
        model.SetCell(Parse("A1"), "Item, \"Quoted\"");
        model.SetCell(Parse("B1"), "42");
        model.SetCell(Parse("C1"), "=B1*2");

        var csvPath = Path.Combine(_tempDir, "sales.csv");
        SheetSerializer.Save(model, csvPath);
        var fromCsv = SheetSerializer.Load(csvPath);
        Assert.Equal("Item, \"Quoted\"", fromCsv.GetValue(Parse("A1")).Text);
        Assert.Equal(84, fromCsv.GetValue(Parse("C1")).Number);

        var fsheetPath = Path.Combine(_tempDir, "sales.fsheet");
        SheetSerializer.Save(model, fsheetPath);
        var fromJson = SheetSerializer.Load(fsheetPath);
        Assert.Equal("=B1*2", fromJson.GetRaw(Parse("C1")));
        Assert.Equal(84, fromJson.GetValue(Parse("C1")).Number);
    }

    [Fact]
    public void SheetToPdfConverter_ProducesValidPdf()
    {
        Directory.CreateDirectory(_tempDir);
        var pdfPath = Path.Combine(_tempDir, "budget.pdf");
        var model = SampleBudgetFactory.Create();

        SheetToPdfConverter.ExportModelToPdf(model, pdfPath);
        Assert.True(File.Exists(pdfPath));
        var header = File.ReadAllBytes(pdfPath)[..4];
        Assert.Equal("%PDF"u8.ToArray(), header);
    }

    private static CellAddress Parse(string a1)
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
