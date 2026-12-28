using Folio.Sheets.Core.Engine;
using Folio.Sheets.Core.IO;
using Folio.Sheets.Core.Models;
using Xunit;

namespace Folio.Sheets.Tests;

public sealed class SheetsV11ParityTests
{
    [Fact]
    public void PerEdgeBorders_TabColor_DataBar_IconSet_RoundTripXlsx()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"folio_sheets_v11_{Guid.NewGuid():N}.xlsx");
        try
        {
            var sheet = new SheetModel
            {
                Name = "Summary",
                TabColorHex = "#E53935"
            };
            sheet.SetCell(new CellAddress(0, 0), "Metric");
            sheet.SetCell(new CellAddress(0, 1), "Q1");
            sheet.SetCell(new CellAddress(1, 0), "Revenue");
            sheet.SetCell(new CellAddress(1, 1), "120");
            sheet.SetCell(new CellAddress(2, 0), "Profit");
            sheet.SetCell(new CellAddress(2, 1), "45");

            sheet.SetStyle(new CellAddress(1, 1), new CellStyle(
                Bold: true,
                WrapText: true,
                BorderTop: "thin",
                BorderBottom: "double",
                BorderLeft: "medium",
                BorderColorHex: "#1E88E5"));

            sheet.ConditionalFormats.Add(new ConditionalFormatRule(
                new CellRange(new CellAddress(1, 1), new CellAddress(2, 1)),
                ConditionalFormatKind.DataBar,
                0,
                "#4F8CFF"));

            sheet.ConditionalFormats.Add(new ConditionalFormatRule(
                new CellRange(new CellAddress(1, 1), new CellAddress(2, 1)),
                ConditionalFormatKind.IconSet,
                0,
                "#22C55E"));

            SheetSerializer.SaveWorkbook([sheet], tmp);

            var loaded = SheetSerializer.LoadWorkbook(tmp);
            Assert.Single(loaded);
            var s = loaded[0];
            Assert.Equal("Summary", s.Name);
            Assert.Equal("#E53935", s.TabColorHex);

            var st = s.GetStyle(new CellAddress(1, 1));
            Assert.True(st.Bold);
            Assert.True(st.WrapText);
            Assert.Equal("thin", st.BorderTop);
            Assert.Equal("double", st.BorderBottom);
            Assert.Equal("medium", st.BorderLeft);
            Assert.Null(st.BorderRight);
            Assert.Equal("#1E88E5", st.BorderColorHex);

            Assert.Contains(s.ConditionalFormats, r => r.Kind == ConditionalFormatKind.DataBar);
            Assert.Contains(s.ConditionalFormats, r => r.Kind == ConditionalFormatKind.IconSet);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Theory]
    [InlineData(SheetChartType.Bar)]
    [InlineData(SheetChartType.StackedBar)]
    [InlineData(SheetChartType.Line)]
    [InlineData(SheetChartType.Area)]
    [InlineData(SheetChartType.Scatter)]
    [InlineData(SheetChartType.Pie)]
    public void EmbeddedOoxmlCharts_RoundTripAllSixChartTypesInXlsx(SheetChartType kind)
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"folio_chart_{kind}_{Guid.NewGuid():N}.xlsx");
        try
        {
            var sheet = new SheetModel { Name = "Data" };
            sheet.SetCell(new CellAddress(0, 0), "Quarter");
            sheet.SetCell(new CellAddress(0, 1), "Sales");
            sheet.SetCell(new CellAddress(0, 2), "Costs");
            sheet.SetCell(new CellAddress(1, 0), "Q1");
            sheet.SetCell(new CellAddress(1, 1), "100");
            sheet.SetCell(new CellAddress(1, 2), "60");
            sheet.SetCell(new CellAddress(2, 0), "Q2");
            sheet.SetCell(new CellAddress(2, 1), "140");
            sheet.SetCell(new CellAddress(2, 2), "75");

            sheet.EmbeddedCharts.Add(new EmbeddedSheetChart
            {
                Title = $"{kind} Overview",
                Kind = kind,
                SourceRangeA1 = "A1:C3",
                X = 240,
                Y = 64,
                Width = 420,
                Height = 260
            });

            SheetSerializer.SaveWorkbook([sheet], tmp);
            var loaded = SheetSerializer.LoadWorkbook(tmp);

            Assert.Single(loaded);
            Assert.Single(loaded[0].EmbeddedCharts);
            var chart = loaded[0].EmbeddedCharts[0];
            Assert.Equal(kind, chart.Kind);
            Assert.Equal($"{kind} Overview", chart.Title);
            Assert.Equal("A1:C3", chart.SourceRangeA1);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void Sparklines_EvaluateValues_AndRoundTripFsheet()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"folio_spark_{Guid.NewGuid():N}.fsheet");
        try
        {
            var sheet = new SheetModel { Name = "KPIs", TabColorHex = "#22C55E" };
            sheet.SetCell(new CellAddress(0, 0), "10");
            sheet.SetCell(new CellAddress(0, 1), "-5");
            sheet.SetCell(new CellAddress(0, 2), "25");
            sheet.SetCell(new CellAddress(0, 3), "40");

            var spark = new CellSparkline("A1:D1", SparklineKind.WinLoss, "#F59E0B");
            sheet.SetSparkline(new CellAddress(0, 4), spark);

            var vals = sheet.EvaluateSparklineValues(spark);
            Assert.Equal([10d, -5d, 25d, 40d], vals);

            sheet.EmbeddedCharts.Add(new EmbeddedSheetChart
            {
                Title = "Trend",
                Kind = SheetChartType.Area,
                SourceRangeA1 = "A1:D1"
            });

            SheetSerializer.SaveWorkbook([sheet], tmp);
            var loaded = SheetSerializer.LoadWorkbook(tmp);

            Assert.Single(loaded);
            Assert.Equal("#22C55E", loaded[0].TabColorHex);
            var loadedSpark = loaded[0].GetSparkline(new CellAddress(0, 4));
            Assert.NotNull(loadedSpark);
            Assert.Equal("A1:D1", loadedSpark.SourceRangeA1);
            Assert.Equal(SparklineKind.WinLoss, loadedSpark.Kind);
            Assert.Equal("#F59E0B", loadedSpark.ColorHex);
            Assert.Single(loaded[0].EmbeddedCharts);
            Assert.Equal(SheetChartType.Area, loaded[0].EmbeddedCharts[0].Kind);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public async Task V12Fixes_SessionUndoAndXlsxRoundTrip_PreservesScatterValueAxesChartBoundsAndSparklines()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"folio_v12_sheet_{Guid.NewGuid():N}.xlsx");
        try
        {
            var sheet = new SheetModel { Name = "Analytics" };
            sheet.SetCell(new CellAddress(0, 0), "X");
            sheet.SetCell(new CellAddress(0, 1), "Y");
            sheet.SetCell(new CellAddress(1, 0), "1");
            sheet.SetCell(new CellAddress(1, 1), "10");
            sheet.SetCell(new CellAddress(2, 0), "2");
            sheet.SetCell(new CellAddress(2, 1), "25");

            await using var session = new Folio.Sheets.Core.Services.SheetDocumentSession(sheet);
            session.SetSheetTabColor("#F59E0B");
            Assert.True(session.IsDirty);
            Assert.True(session.Undo());
            Assert.Null(session.Model.TabColorHex);
            Assert.True(session.Redo());
            Assert.Equal("#F59E0B", session.Model.TabColorHex);

            session.SetSparkline(new CellAddress(1, 3), new CellSparkline("A2:B2", SparklineKind.Column, "#10B981"));
            var chart = new EmbeddedSheetChart { Title = "XY Scatter", Kind = SheetChartType.Scatter, SourceRangeA1 = "A1:B3", X = 480, Y = 112, Width = 500, Height = 288 };
            session.AddEmbeddedChart(chart);
            session.UpdateEmbeddedChartGeometry(chart.Id, 600, 140, 500, 288);
            Assert.Equal(600, session.Model.EmbeddedCharts[0].X);

            await session.SaveAsAsync(tmp);

            // Verify ScatterChart XML uses TWO ValueAxis elements (ISO/IEC 29500 compliant)
            using (var xlDoc = DocumentFormat.OpenXml.Packaging.SpreadsheetDocument.Open(tmp, false))
            {
                var wsPart = xlDoc.WorkbookPart!.WorksheetParts.First();
                var chartPart = wsPart.DrawingsPart!.ChartParts.First();
                var plotArea = chartPart.ChartSpace!.GetFirstChild<DocumentFormat.OpenXml.Drawing.Charts.Chart>()!.PlotArea!;
                Assert.Equal(2, plotArea.Elements<DocumentFormat.OpenXml.Drawing.Charts.ValueAxis>().Count());
                Assert.Empty(plotArea.Elements<DocumentFormat.OpenXml.Drawing.Charts.CategoryAxis>());
            }

            // Reload and verify TabColor, Sparkline (.xlsx x14:sparklineGroups), AND Chart anchor position survived!
            var reloaded = SheetSerializer.LoadWorkbook(tmp);
            Assert.Equal("#F59E0B", reloaded[0].TabColorHex);
            var sp = reloaded[0].GetSparkline(new CellAddress(1, 3));
            Assert.NotNull(sp);
            Assert.Equal(SparklineKind.Column, sp.Kind);
            Assert.Single(reloaded[0].EmbeddedCharts);
            Assert.Equal(SheetChartType.Scatter, reloaded[0].EmbeddedCharts[0].Kind);
            Assert.Equal(600, reloaded[0].EmbeddedCharts[0].X);
            Assert.Equal(140, reloaded[0].EmbeddedCharts[0].Y);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }
}
