using Folio.Core.Abstractions;
using Folio.Design.Core.Engine;
using Folio.Design.Core.IO;
using Folio.Design.Core.Models;
using Folio.Design.Core.Services;
using Xunit;

namespace Folio.Design.Tests;

public sealed class DesignV8Tests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_design_{Guid.NewGuid():N}");

    [Fact]
    public async Task SaveAndLoad_RoundTripsFdesignAndSvgAndExportsPngPdf()
    {
        Directory.CreateDirectory(_tempDir);
        var model = SampleDesignFactory.CreateSampleWorkspace();
        var fdesignPath = Path.Combine(_tempDir, "arch.fdesign");
        await DesignSerializer.SaveAsync(model, fdesignPath);

        var loaded = await DesignSerializer.LoadAsync(fdesignPath);
        Assert.Equal(2, loaded.Pages.Count);
        Assert.Contains(loaded.Pages[0].Nodes, n => n.Kind == DesignNodeKind.Cylinder && n.Name == "Primary DB");
        Assert.Contains(loaded.Pages[0].Nodes, n => n.IsConnector && n.Text == "HTTPS");

        // SVG export + import round-trip
        var svg = DesignSerializer.ExportSvg(loaded.Pages[0]);
        Assert.Contains("<svg", svg, StringComparison.Ordinal);
        Assert.Contains("linearGradient", svg, StringComparison.Ordinal);
        var imported = DesignSerializer.ImportSvg(svg, "Reimported");
        Assert.NotEmpty(imported.Pages[0].Nodes);

        // High-DPI PNG export
        var png = DesignSerializer.RenderPageToPng(loaded.Pages[0], scale: 2.0);
        Assert.True(png.Length > 2000);
        Assert.Equal(0x89, png[0]);
        Assert.Equal(0x50, png[1]);

        // PDF converter
        var pdfPath = Path.Combine(_tempDir, "arch.pdf");
        var conv = new DesignToPdfConverter();
        await conv.ConvertAsync(new ConversionRequest(fdesignPath, pdfPath, ".fdesign", ".pdf"));
        Assert.True(File.Exists(pdfPath));
        Assert.True(new FileInfo(pdfPath).Length > 2000);
    }

    [Fact]
    public void AutoLayout_SmartConnectors_MermaidImport_And_CssGenerator_Work()
    {
        // Flex Auto-Layout on Frame
        var page = new DesignPage { Name = "Flex" };
        var frame = new DesignNode
        {
            Id = "f1", Name = "Toolbar", Kind = DesignNodeKind.Frame,
            X = 100, Y = 100, Width = 100, Height = 60,
            AutoLayout = AutoLayoutDirection.Horizontal, LayoutPadding = 16, LayoutGap = 12
        };
        var b1 = new DesignNode { Id = "b1", ParentId = "f1", X = 110, Y = 110, Width = 80, Height = 36 };
        var b2 = new DesignNode { Id = "b2", ParentId = "f1", X = 110, Y = 110, Width = 90, Height = 36 };
        page.Nodes.AddRange([frame, b1, b2]);

        var count = DesignLayoutEngine.ApplyAutoLayout(page, frame);
        Assert.Equal(2, count);
        Assert.Equal(116, b1.X);
        Assert.Equal(116 + 80 + 12, b2.X);
        Assert.True(frame.Width >= 16 + 80 + 12 + 90 + 16);

        // Smart Connector tracks moved target
        var conn = new DesignNode { Kind = DesignNodeKind.Connector, SourceNodeId = b1.Id, TargetNodeId = b2.Id, Routing = ConnectorRouting.Orthogonal };
        page.Nodes.Add(conn);
        var r1 = DesignLayoutEngine.ComputeConnectorRoute(page, conn);
        Assert.True(r1.Points.Count >= 4);
        b2.X += 200;
        var r2 = DesignLayoutEngine.ComputeConnectorRoute(page, conn);
        Assert.True(r2.Points[^1].X > r1.Points[^1].X + 150);

        // Mermaid importer
        var mermaid = """
            flowchart LR
              U([Client]) -->|HTTPS| G[API Gateway]
              G --> D{Valid?}
              D -->|Yes| DB[(Postgres)]
            """;
        var mPage = MermaidDiagramImporter.ParseToPage(mermaid);
        Assert.Contains(mPage.Nodes, n => n.Kind == DesignNodeKind.Pill && n.Text == "Client");
        Assert.Contains(mPage.Nodes, n => n.Kind == DesignNodeKind.Diamond && n.Text == "Valid?");
        Assert.Contains(mPage.Nodes, n => n.Kind == DesignNodeKind.Cylinder && n.Text == "Postgres");
        Assert.Equal(3, mPage.Nodes.Count(n => n.IsConnector));

        // Dev CSS generator
        frame.GradientEndHex = "#7C3AED";
        var css = DesignCssGenerator.GenerateCss(frame);
        Assert.Contains("display: flex;", css, StringComparison.Ordinal);
        Assert.Contains("linear-gradient", css, StringComparison.Ordinal);
    }

    [Fact]
    public void Session_UndoRedoAndPrintWork()
    {
        var session = DesignDocumentModule.CreateNew(withSample: false);
        Assert.False(session.IsDirty);
        session.ExecuteMutation("Add Box", doc => doc.Pages[0].Nodes.Add(new DesignNode { Name = "Box" }));
        Assert.True(session.IsDirty);
        Assert.Single(session.Model.Pages[0].Nodes);

        Assert.True(session.Undo());
        Assert.Empty(session.Model.Pages[0].Nodes);
        Assert.True(session.Redo());
        Assert.Single(session.Model.Pages[0].Nodes);
    }

    [Fact]
    public async Task V10_MermaidSubgraphAndExport_DevTailwindSvg_ShapesAndComments_Work()
    {
        Directory.CreateDirectory(_tempDir);
        var mermaid = """
            flowchart LR
              subgraph Cloud
                A([Client]) -->|TLS| B[Gateway] --> C[(DB)]
              end
            """;
        var page = MermaidDiagramImporter.ParseToPage(mermaid, "Arch");
        Assert.Contains(page.Nodes, n => n.IsFrame && n.Name == "Cloud");
        Assert.Equal(2, page.Nodes.Count(n => n.IsConnector));
        var exportedMermaid = MermaidDiagramImporter.ExportFromPage(page, leftToRight: true);
        Assert.Contains("flowchart LR", exportedMermaid, StringComparison.Ordinal);
        Assert.Contains("subgraph", exportedMermaid, StringComparison.Ordinal);
        Assert.Contains("-->|TLS|", exportedMermaid, StringComparison.Ordinal);

        // New shapes + Diamond arrow + Comments round-trip
        var cloud = new DesignNode { Name = "Cluster", Kind = DesignNodeKind.Cloud, X = 10, Y = 10, Width = 180, Height = 90, Text = "K8s" };
        var doc = new DesignNode { Name = "Spec", Kind = DesignNodeKind.Document, X = 240, Y = 10, Width = 150, Height = 80, Text = "Report" };
        var conn = new DesignNode { Name = "Edge", Kind = DesignNodeKind.Connector, SourceNodeId = cloud.Id, TargetNodeId = doc.Id, EndArrow = ArrowHeadStyle.Diamond };
        page.Nodes.AddRange([cloud, doc, conn]);
        page.Comments.Add(new DesignComment { X = 100, Y = 50, Text = "Check SLA", Author = "Lead" });

        var svg = DesignSerializer.ExportSvg(page, transparentBackground: true);
        Assert.Contains("<path d=", svg, StringComparison.Ordinal);
        Assert.DoesNotContain($"fill=\"{page.BackgroundHex}\" />", svg, StringComparison.Ordinal);

        var selPng = DesignSerializer.RenderNodesToPng(page, [cloud.Id, doc.Id], scale: 2.0, transparentBackground: true);
        Assert.True(selPng.Length > 500);

        var tw = DesignCssGenerator.GenerateTailwind(cloud);
        Assert.Contains("class=\"", tw, StringComparison.Ordinal);
        var svgSnippet = DesignCssGenerator.GenerateSvgSnippet(cloud);
        Assert.Contains("<svg", svgSnippet, StringComparison.Ordinal);

        var model = new DesignDocumentModel { Title = "V10", Pages = [page] };
        var path = Path.Combine(_tempDir, "v10.fdesign");
        await DesignSerializer.SaveAsync(model, path);
        var loaded = await DesignSerializer.LoadAsync(path);
        Assert.Single(loaded.Pages[0].Comments);
        Assert.Equal("Check SLA", loaded.Pages[0].Comments[0].Text);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
