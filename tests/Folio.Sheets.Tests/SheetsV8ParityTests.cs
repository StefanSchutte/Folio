using Folio.Sheets.Core.Engine;
using Folio.Sheets.Core.IO;
using Folio.Sheets.Core.Models;
using Xunit;

namespace Folio.Sheets.Tests;

public sealed class SheetsV8ParityTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_sheets_v8_{Guid.NewGuid():N}");

    [Fact]
    public void NamedRanges_Notes_GoalSeek_FormatAsTable_Audit_And_XlsxRoundTrip_Work()
    {
        Directory.CreateDirectory(_tempDir);
        var model = new SheetModel { Name = "Model" };
        model.SetCellsBatch(new Dictionary<CellAddress, string>
        {
            [new(0, 0)] = "Item", [new(0, 1)] = "Qty", [new(0, 2)] = "Price", [new(0, 3)] = "Total",
            [new(1, 0)] = "Pro",  [new(1, 1)] = "10",  [new(1, 2)] = "25",    [new(1, 3)] = "=B2*C2",
            [new(2, 0)] = "Team", [new(2, 1)] = "5",   [new(2, 2)] = "40",    [new(2, 3)] = "=B3*C3",
            [new(4, 0)] = "Tax",  [new(4, 1)] = "0.15"
        });

        // Named Ranges
        model.SetNamedRange("TaxRate", "B5");
        model.SetNamedRange("LineTotals", "D2:D3");
        model.SetCellsBatch(new Dictionary<CellAddress, string>
        {
            [new(5, 1)] = "=SUM(LineTotals)*(1+TaxRate)"
        });
        Assert.Equal(517.5, model.GetValue(new CellAddress(5, 1)).Number, precision: 4);

        // Formula Auditing (Precedents / Dependents)
        var precs = model.GetPrecedents(new CellAddress(5, 1));
        Assert.Contains(new CellAddress(4, 1), precs);
        Assert.Contains(new CellAddress(1, 3), precs);
        Assert.Contains(new CellAddress(5, 1), model.GetDependents(new CellAddress(4, 1)));

        // Goal Seek: find Qty in B2 so D2 (=B2*C2) equals 1000 (expected B2 = 40)
        var seek = SheetDataTools.GoalSeek(model, new CellAddress(1, 3), 1000, new CellAddress(1, 1));
        Assert.True(seek.Converged);
        Assert.Equal(40.0, seek.Solution, precision: 3);

        // Cell Notes & Format as Table
        model.SetNote(new CellAddress(1, 0), "Enterprise tier verified");
        Assert.Equal("Enterprise tier verified", model.GetNote(new CellAddress(1, 0)));
        var styled = SheetDataTools.FormatAsTable(model, new CellRange(new(0, 0), new(2, 3)), addTotalRow: true);
        Assert.True(styled >= 12);
        Assert.Equal("Total", model.GetRaw(new CellAddress(3, 0)));
        Assert.Equal(1200.0, model.GetValue(new CellAddress(3, 3)).Number, precision: 3);

        // Real .xlsx round-trip of Notes & NamedRanges
        var xlsxPath = Path.Combine(_tempDir, "v8.xlsx");
        SheetSerializer.SaveWorkbook([model], xlsxPath);
        var loaded = SheetSerializer.LoadWorkbook(xlsxPath)[0];
        Assert.Equal("Enterprise tier verified", loaded.GetNote(new CellAddress(1, 0)));
        Assert.True(loaded.NamedRanges.ContainsKey("TaxRate"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
