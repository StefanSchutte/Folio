using Folio.Design.Core.Engine;
using Folio.Design.Core.IO;
using Folio.Design.Core.Models;
using Xunit;

namespace Folio.Design.Tests;

public sealed class DesignV11ParityTests
{
    [Fact]
    public void RulerGuides_SnapMovingNode_AndAltRedlinesMeasureGaps()
    {
        var page = new DesignPage
        {
            VerticalGuides = [120],
            HorizontalGuides = [200]
        };
        var frame = new DesignNode { Name = "Frame", Kind = DesignNodeKind.Frame, X = 0, Y = 0, Width = 400, Height = 300 };
        var boxA = new DesignNode { Name = "A", X = 40, Y = 60, Width = 80, Height = 40 };
        var boxB = new DesignNode { Name = "B", X = 180, Y = 60, Width = 80, Height = 40 };
        page.Nodes.AddRange([frame, boxA, boxB]);

        var (sx, sy, guides) = DesignLayoutEngine.ComputeSnap(page, boxA, 118, 198, snapToGrid: false);
        Assert.Equal(120, sx);
        Assert.Equal(200, sy);
        Assert.Equal(2, guides.Count);

        var gapLines = DesignLayoutEngine.ComputeAltDistanceRedlines(boxA, boxB);
        Assert.Contains(gapLines, l => Math.Abs(l.DistancePx - 60) < 0.1);

        var insetLines = DesignLayoutEngine.ComputeAltDistanceRedlines(boxA, frame);
        Assert.Equal(4, insetLines.Count);
        Assert.Contains(insetLines, l => Math.Abs(l.DistancePx - 40) < 0.1);
        Assert.Contains(insetLines, l => Math.Abs(l.DistancePx - 60) < 0.1);
    }

    [Fact]
    public void RadialGradient_BlurredShadow_AndFrameClipContent_ExportToSvgCssAndPng()
    {
        var frame = new DesignNode
        {
            Name = "Card",
            Kind = DesignNodeKind.Frame,
            X = 20, Y = 20, Width = 240, Height = 160,
            ClipContent = true
        };
        var circle = new DesignNode
        {
            Name = "GlowOrb",
            Kind = DesignNodeKind.Ellipse,
            ParentId = frame.Id,
            X = 60, Y = 50, Width = 120, Height = 120,
            FillHex = "#4F8CFF",
            GradientEndHex = "#1E293B",
            GradientKind = DesignGradientKind.Radial,
            HasShadow = true,
            ShadowColorHex = "#88000000",
            ShadowBlur = 18,
            ShadowOffsetX = 4,
            ShadowOffsetY = 8
        };
        var page = new DesignPage { Nodes = [frame, circle] };

        var css = DesignCssGenerator.GenerateCss(circle);
        Assert.Contains("radial-gradient(circle, #4F8CFF, #1E293B)", css, StringComparison.Ordinal);
        Assert.Contains("box-shadow: 4px 8px 18px #88000000", css, StringComparison.Ordinal);

        var frameCss = DesignCssGenerator.GenerateCss(frame);
        Assert.Contains("overflow: hidden;", frameCss, StringComparison.Ordinal);

        var svg = DesignSerializer.ExportSvg(page);
        Assert.Contains("<radialGradient", svg, StringComparison.Ordinal);
        Assert.Contains("<clipPath id=\"clip_", svg, StringComparison.Ordinal);
        Assert.Contains("dx=\"4\" dy=\"8\"", svg, StringComparison.Ordinal);

        var png = DesignSerializer.RenderPageToPng(page, scale: 1.0);
        Assert.True(png.Length > 500);
    }

    [Theory]
    [InlineData(VectorBooleanOp.Union)]
    [InlineData(VectorBooleanOp.Subtract)]
    [InlineData(VectorBooleanOp.Intersect)]
    [InlineData(VectorBooleanOp.Exclude)]
    public void VectorBooleanOperations_ProduceValidEditableBezierPath(VectorBooleanOp op)
    {
        var rect = new DesignNode { Name = "R1", Kind = DesignNodeKind.Rectangle, X = 40, Y = 40, Width = 120, Height = 100, CornerRadius = 8, FillHex = "#4F8CFF" };
        var oval = new DesignNode { Name = "E1", Kind = DesignNodeKind.Ellipse, X = 90, Y = 60, Width = 110, Height = 100, FillHex = "#2DD4BF" };

        var result = DesignVectorEngine.PerformBooleanOp([rect, oval], op);
        Assert.NotNull(result);
        Assert.Equal(DesignNodeKind.Path, result.Kind);
        Assert.True(result.IsClosedPath);
        Assert.True(result.BezierAnchors.Count >= 3);
        Assert.True(result.Width > 10 && result.Height > 10);

        var page = new DesignPage { Nodes = [result] };
        var svg = DesignSerializer.ExportSvg(page);
        Assert.Contains("<path d=\"M ", svg, StringComparison.Ordinal);
        Assert.Contains(" Z\"", svg, StringComparison.Ordinal);

        var png = DesignSerializer.RenderPageToPng(page, scale: 1.0);
        Assert.True(png.Length > 200);
    }

    [Fact]
    public void V12Fixes_MermaidSubgraphsDoNotOverlap_BooleanSubtractPreservesHoles_FlipAndSingleBoxShadow()
    {
        // 1. Mermaid subgraph layout must arrange child nodes without stacking at (0,0)
        const string mermaid = """
            flowchart LR
              subgraph Backend
                API[API Gateway] --> DB[(Postgres)]
              end
              Client([Web Client]) --> API
            """;
        var page = MermaidDiagramImporter.ParseToPage(mermaid);
        var api = page.Nodes.Single(n => n.Text.Contains("API", StringComparison.Ordinal));
        var db = page.Nodes.Single(n => n.Text.Contains("Postgres", StringComparison.Ordinal));
        var client = page.Nodes.Single(n => n.Text.Contains("Web Client", StringComparison.Ordinal));
        var frame = page.Nodes.Single(n => n.IsFrame);

        Assert.True(db.X > api.X + api.Width * 0.5, $"Expected DB ({db.X}) to lie right of API ({api.X}) inside subgraph");
        Assert.True(api.X >= frame.X && api.X + api.Width <= frame.X + frame.Width);
        Assert.True(db.X >= frame.X && db.X + db.Width <= frame.X + frame.Width);
        Assert.True(frame.X > client.X + client.Width * 0.5, $"Expected subgraph frame ({frame.X}) right of Client ({client.X})");

        // 2. Boolean Subtract concentric hole preserves inner contour (IsSubPathStart + fill-rule="evenodd")
        var outer = new DesignNode { Name = "Outer", Kind = DesignNodeKind.Rectangle, X = 0, Y = 0, Width = 160, Height = 160 };
        var inner = new DesignNode { Name = "Inner", Kind = DesignNodeKind.Rectangle, X = 40, Y = 40, Width = 80, Height = 80 };
        var donut = DesignVectorEngine.PerformBooleanOp([outer, inner], VectorBooleanOp.Subtract);
        Assert.NotNull(donut);
        Assert.Contains(donut.BezierAnchors, a => a.IsSubPathStart);
        var donutSvg = DesignSerializer.ExportSvg(new DesignPage { Nodes = [donut] });
        Assert.Contains("fill-rule=\"evenodd\"", donutSvg, StringComparison.Ordinal);

        // 3. Flip H/V mirrors BezierAnchors and their tangent handles
        var pathNode = new DesignNode
        {
            Kind = DesignNodeKind.Path,
            Width = 100,
            Height = 80,
            BezierAnchors = [new BezierAnchor(10, 20, -5, 4, 8, -3), new BezierAnchor(90, 60, -6, 2, 0, 0)]
        };
        DesignVectorEngine.FlipNodeGeometry(pathNode, horizontal: true);
        Assert.Equal(90, pathNode.BezierAnchors[0].X);
        Assert.Equal(5, pathNode.BezierAnchors[0].InDx);
        Assert.Equal(-8, pathNode.BezierAnchors[0].OutDx);

        // 4. Dev Mode CSS emits exactly ONE box-shadow declaration
        var shadowed = new DesignNode { Name = "Card", HasShadow = true, ShadowOffsetX = 2, ShadowOffsetY = 6, ShadowBlur = 12, ShadowColorHex = "#55000000" };
        var css = DesignCssGenerator.GenerateCss(shadowed);
        Assert.Equal(1, css.Split("box-shadow:", StringSplitOptions.None).Length - 1);
    }
}
