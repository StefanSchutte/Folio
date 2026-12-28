using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Folio.Design.Core.Engine;
using Folio.Design.Core.Models;

namespace Folio.Design.UI.Controls;

public enum DesignTool
{
    Select,
    Hand,
    Frame,
    Rectangle,
    Ellipse,
    Diamond,
    Text,
    Connector,
    Pen,
    Pencil,
    Eyedropper,
    Sticky,
    Comment
}

public sealed class DesignCanvasControl : Control
{
    private const double RulerSize = 20.0;

    private enum InteractionMode
    {
        None, Pan, Move, Resize, Rotate, DrawShape, DrawConnector, DragConnectorStart, DragConnectorEnd,
        DrawPencil, DrawPenHandle, DragBezierAnchor, DragBezierInHandle, DragBezierOutHandle,
        DragVGuide, DragHGuide, Marquee
    }

    private readonly Dictionary<string, Bitmap> _imageCache = new(StringComparer.Ordinal);
    private readonly List<SnapGuide> _activeGuides = [];
    private readonly List<DesignPoint> _pencilPoints = [];
    private readonly List<BezierAnchor> _penAnchors = [];

    private InteractionMode _mode = InteractionMode.None;
    private Point _dragStartScreen;
    private Point _dragStartWorld;
    private Point _currentWorld;
    private Point _currentScreen;
    private double _panStartX;
    private double _panStartY;
    private string? _resizeHandle;
    private Dictionary<string, (double X, double Y, double W, double H, double Rot, List<DesignPoint>? Pts, List<BezierAnchor>? Anchors)> _initialBounds = new(StringComparer.Ordinal);
    private string? _hoveredNodeId;
    private bool _altHeld;
    private (string NodeId, AnchorSide Side)? _connectorStart;
    private string? _draggingConnectorId;
    private (double X, double Y, double EndX, double EndY, string? SrcId, AnchorSide SrcSide, string? DstId, AnchorSide DstSide)? _initialConnectorState;
    private string? _editingBezierNodeId;
    private int _editingBezierIndex = -1;
    private List<BezierAnchor>? _initialBezierAnchors;
    private int _draggingGuideIndex = -1;
    private double _draggingGuideValue;
    private bool _spacePan;

    public DesignCanvasControl()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    public DesignPage? Page { get; set; }
    public DesignTool ActiveTool { get; set; } = DesignTool.Select;
    public HashSet<string> SelectedIds { get; } = new(StringComparer.Ordinal);
    public double Zoom { get; set; } = 1.0;
    public double PanX { get; set; } = 36;
    public double PanY { get; set; } = 28;
    public bool ShowGrid { get; set; } = true;
    public bool SnapToGrid { get; set; } = true;
    public bool ShowRulers { get; set; } = true;

    public event Action? SelectionChanged;
    public event Action<string, Action<DesignDocumentModel>>? CommitMutation;
    public event Action<DesignNode>? InlineEditRequested;
    public event Action? ViewportChanged;
    public event Action<DesignTool>? ToolChanged;
    public event Action<Point>? CommentPinPlaced;
    public event Action<string>? CommentPinClicked;
    public event Action<string>? ColorSampled;

    public Point ScreenToWorld(Point p) => new((p.X - PanX) / Zoom, (p.Y - PanY) / Zoom);
    public Point WorldToScreen(Point p) => new(p.X * Zoom + PanX, p.Y * Zoom + PanY);

    public void ZoomToFit()
    {
        if (Page is null || Bounds.Width < 50 || Bounds.Height < 50) return;
        var (minX, minY, w, h) = Folio.Design.Core.IO.DesignSerializer.GetPageBounds(Page, 40);
        var sx = (Bounds.Width - 48) / Math.Max(100, w);
        var sy = (Bounds.Height - 48) / Math.Max(100, h);
        Zoom = Math.Clamp(Math.Min(sx, sy), 0.15, 2.5);
        PanX = (Bounds.Width - w * Zoom) / 2.0 - minX * Zoom;
        PanY = (Bounds.Height - h * Zoom) / 2.0 - minY * Zoom;
        ViewportChanged?.Invoke();
        InvalidateVisual();
    }

    public void ZoomToSelection()
    {
        if (Page is null || SelectedIds.Count == 0 || Bounds.Width < 50 || Bounds.Height < 50)
        {
            ZoomToFit();
            return;
        }
        var selected = Page.Nodes.Where(n => n.IsVisible && SelectedIds.Contains(n.Id)).ToList();
        if (selected.Count == 0) { ZoomToFit(); return; }
        var tempPage = new DesignPage { Nodes = selected };
        var (minX, minY, w, h) = Folio.Design.Core.IO.DesignSerializer.GetPageBounds(tempPage, 48);
        var sx = (Bounds.Width - 48) / Math.Max(100, w);
        var sy = (Bounds.Height - 48) / Math.Max(100, h);
        Zoom = Math.Clamp(Math.Min(sx, sy), 0.25, 3.0);
        PanX = (Bounds.Width - w * Zoom) / 2.0 - minX * Zoom;
        PanY = (Bounds.Height - h * Zoom) / 2.0 - minY * Zoom;
        ViewportChanged?.Invoke();
        InvalidateVisual();
    }

    public void PanToPoint(double worldX, double worldY)
    {
        PanX = Bounds.Width / 2.0 - worldX * Zoom;
        PanY = Bounds.Height / 2.0 - worldY * Zoom;
        ViewportChanged?.Invoke();
        InvalidateVisual();
    }

    public void SetZoomCentered(double newZoom)
    {
        var clamped = Math.Clamp(newZoom, 0.1, 8.0);
        var center = new Point(Bounds.Width / 2.0, Bounds.Height / 2.0);
        var worldCenter = ScreenToWorld(center);
        Zoom = clamped;
        PanX = center.X - worldCenter.X * Zoom;
        PanY = center.Y - worldCenter.Y * Zoom;
        ViewportChanged?.Invoke();
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var ctx = context;
        base.Render(ctx);
        var page = Page;
        var bgColor = ParseColor(page?.BackgroundHex, Color.FromRgb(13, 17, 23));
        ctx.FillRectangle(new SolidColorBrush(bgColor), new Rect(Bounds.Size));

        if (ShowGrid)
            DrawDotGrid(ctx);

        if (page is null) return;

        using (ctx.PushTransform(Matrix.CreateScale(Zoom, Zoom) * Matrix.CreateTranslation(PanX, PanY)))
        {
            // Draw Frames first, then Shapes (respecting Frame ClipContent), then Connectors on top
            foreach (var node in page.Nodes.Where(n => n.IsVisible && n.IsFrame))
                DrawNode(ctx, page, node);
            foreach (var node in page.Nodes.Where(n => n.IsVisible && !n.IsFrame && !n.IsConnector))
            {
                DesignNode? clipFrame = !string.IsNullOrEmpty(node.ParentId)
                    ? page.Nodes.FirstOrDefault(f => f.IsFrame && f.IsVisible && f.ClipContent && string.Equals(f.Id, node.ParentId, StringComparison.Ordinal))
                    : null;
                if (clipFrame is not null)
                {
                    using (ctx.PushClip(new RoundedRect(new Rect(clipFrame.X, clipFrame.Y, Math.Max(4, clipFrame.Width), Math.Max(4, clipFrame.Height)), clipFrame.CornerRadius)))
                        DrawNode(ctx, page, node);
                }
                else
                {
                    DrawNode(ctx, page, node);
                }
            }
            foreach (var node in page.Nodes.Where(n => n.IsVisible && n.IsConnector))
                DrawConnector(ctx, page, node);

            // Draggable Ruler Guides (cyan)
            if (ShowRulers)
            {
                var rulerGuidePen = new Pen(new SolidColorBrush(Color.FromRgb(56, 189, 248)), 1.0 / Zoom, DashStyle.Dash);
                var minWx = ScreenToWorld(new Point(0, 0)).X;
                var maxWx = ScreenToWorld(new Point(Bounds.Width, 0)).X;
                var minWy = ScreenToWorld(new Point(0, 0)).Y;
                var maxWy = ScreenToWorld(new Point(0, Bounds.Height)).Y;
                foreach (var vg in page.VerticalGuides)
                    ctx.DrawLine(rulerGuidePen, new Point(vg, minWy), new Point(vg, maxWy));
                foreach (var hg in page.HorizontalGuides)
                    ctx.DrawLine(rulerGuidePen, new Point(minWx, hg), new Point(maxWx, hg));

                if (_mode == InteractionMode.DragVGuide)
                    ctx.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(34, 211, 238)), 1.5 / Zoom), new Point(_draggingGuideValue, minWy), new Point(_draggingGuideValue, maxWy));
                else if (_mode == InteractionMode.DragHGuide)
                    ctx.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(34, 211, 238)), 1.5 / Zoom), new Point(minWx, _draggingGuideValue), new Point(maxWx, _draggingGuideValue));
            }

            // Smart Snap Guides (Figma pink)
            var guidePen = new Pen(new SolidColorBrush(Color.FromRgb(244, 63, 94)), 1.0 / Zoom);
            foreach (var g in _activeGuides)
            {
                if (g.IsVertical)
                    ctx.DrawLine(guidePen, new Point(g.Position, g.Start), new Point(g.Position, g.End));
                else
                    ctx.DrawLine(guidePen, new Point(g.Start, g.Position), new Point(g.End, g.Position));
            }

            // Alt-Hover Distance Redlines (Figma red measurements)
            if (_altHeld && SelectedIds.Count == 1 && _hoveredNodeId is not null &&
                FindNode(SelectedIds.First()) is { IsConnector: false } selNode &&
                FindNode(_hoveredNodeId) is { IsConnector: false } hoverNode &&
                !string.Equals(selNode.Id, hoverNode.Id, StringComparison.Ordinal))
            {
                var redlines = DesignLayoutEngine.ComputeAltDistanceRedlines(selNode, hoverNode);
                var redBrush = new SolidColorBrush(Color.FromRgb(244, 63, 94));
                var redPen = new Pen(redBrush, 1.25 / Zoom);
                foreach (var rl in redlines)
                {
                    ctx.DrawLine(redPen, new Point(rl.X1, rl.Y1), new Point(rl.X2, rl.Y2));
                    var midX = (rl.X1 + rl.X2) / 2.0;
                    var midY = (rl.Y1 + rl.Y2) / 2.0;
                    var lbl = rl.DistancePx.ToString("0", CultureInfo.InvariantCulture);
                    var ft = new FormattedText(lbl, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                        new Typeface("Inter", FontStyle.Normal, FontWeight.SemiBold), Math.Max(8, 10.5 / Zoom), Brushes.White);
                    var padX = 4.0 / Zoom;
                    var padY = 1.5 / Zoom;
                    var pill = new Rect(midX - ft.Width / 2 - padX, midY - ft.Height / 2 - padY, ft.Width + padX * 2, ft.Height + padY * 2);
                    ctx.DrawRectangle(redBrush, null, new RoundedRect(pill, 3.0 / Zoom));
                    ctx.DrawText(ft, new Point(midX - ft.Width / 2, midY - ft.Height / 2));
                }
            }

            // Live Pen Tool preview
            if (_penAnchors.Count > 0)
            {
                var penBrush = new SolidColorBrush(Color.FromRgb(79, 140, 255));
                var penStroke = new Pen(penBrush, 2.0 / Zoom);
                if (_penAnchors.Count >= 2)
                {
                    var geo = BuildBezierStreamGeometry(0, 0, _penAnchors, false);
                    ctx.DrawGeometry(null, penStroke, geo);
                }
                var lastA = _penAnchors[^1];
                ctx.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(140, 79, 140, 255)), 1.2 / Zoom, DashStyle.Dash),
                    new Point(lastA.X, lastA.Y), _currentWorld);
                var hs = 6.0 / Zoom;
                foreach (var a in _penAnchors)
                {
                    ctx.DrawRectangle(Brushes.White, penStroke, new Rect(a.X - hs / 2, a.Y - hs / 2, hs, hs));
                    if (Math.Abs(a.OutDx) > 0.5 || Math.Abs(a.OutDy) > 0.5)
                    {
                        var hIn = new Point(a.X + a.InDx, a.Y + a.InDy);
                        var hOut = new Point(a.X + a.OutDx, a.Y + a.OutDy);
                        var hPen = new Pen(new SolidColorBrush(Color.FromRgb(56, 189, 248)), 1.0 / Zoom);
                        ctx.DrawLine(hPen, hIn, hOut);
                        ctx.DrawEllipse(Brushes.White, hPen, hIn, 3.5 / Zoom, 3.5 / Zoom);
                        ctx.DrawEllipse(Brushes.White, hPen, hOut, 3.5 / Zoom, 3.5 / Zoom);
                    }
                }
            }

            // Live Drag Previews
            if (_mode == InteractionMode.DrawShape)
            {
                var r = MakeRect(_dragStartWorld, _currentWorld);
                ctx.DrawRectangle(new SolidColorBrush(Color.FromArgb(40, 79, 140, 255)), new Pen(new SolidColorBrush(Color.FromRgb(79, 140, 255)), 1.5 / Zoom), r);
            }
            else if (_mode == InteractionMode.DrawConnector)
            {
                var startPt = _connectorStart is { } cs && FindNode(cs.NodeId) is { } sn
                    ? ToAvPoint(DesignLayoutEngine.GetAnchorPoint(sn, cs.Side))
                    : _dragStartWorld;
                ctx.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(45, 212, 191)), 2.0 / Zoom, DashStyle.Dash), startPt, _currentWorld);
            }
            else if (_mode == InteractionMode.DrawPencil && _pencilPoints.Count >= 2)
            {
                var geo = new StreamGeometry();
                using (var gc = geo.Open())
                {
                    gc.BeginFigure(new Point(_pencilPoints[0].X, _pencilPoints[0].Y), false);
                    for (var i = 1; i < _pencilPoints.Count; i++)
                        gc.LineTo(new Point(_pencilPoints[i].X, _pencilPoints[i].Y));
                }
                ctx.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromRgb(79, 140, 255)), 2.5 / Zoom), geo);
            }
            else if (_mode == InteractionMode.Marquee)
            {
                var r = MakeRect(_dragStartWorld, _currentWorld);
                ctx.DrawRectangle(new SolidColorBrush(Color.FromArgb(30, 79, 140, 255)), new Pen(new SolidColorBrush(Color.FromRgb(79, 140, 255)), 1.0 / Zoom), r);
            }

            // Selection outlines, resize/rotate handles & anchor ports
            foreach (var node in page.Nodes.Where(n => n.IsVisible && SelectedIds.Contains(n.Id)))
                DrawSelectionOverlay(ctx, page, node);

            if (ActiveTool == DesignTool.Connector || _mode is InteractionMode.DrawConnector or InteractionMode.DragConnectorStart or InteractionMode.DragConnectorEnd || _hoveredNodeId is not null)
            {
                foreach (var node in page.Nodes.Where(n => n.IsVisible && !n.IsConnector && !n.IsFrame &&
                    (ActiveTool == DesignTool.Connector || _mode is InteractionMode.DrawConnector or InteractionMode.DragConnectorStart or InteractionMode.DragConnectorEnd || string.Equals(n.Id, _hoveredNodeId, StringComparison.Ordinal))))
                {
                    DrawAnchorPorts(ctx, node);
                }
            }

            // Pinned Design Comments (Figma-style numbered bubbles)
            var commentIdx = 1;
            foreach (var c in page.Comments)
            {
                var r = 12.0 / Zoom;
                var center = new Point(c.X, c.Y);
                var fill = c.IsResolved ? Color.FromRgb(52, 211, 153) : Color.FromRgb(245, 158, 11);
                ctx.DrawEllipse(new SolidColorBrush(fill), new Pen(Brushes.White, 1.5 / Zoom), center, r, r);
                var ft = new FormattedText(commentIdx.ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new Typeface("Inter", FontStyle.Normal, FontWeight.Bold), Math.Max(8, 11.0 / Zoom), Brushes.White);
                ctx.DrawText(ft, new Point(center.X - ft.Width / 2.0, center.Y - ft.Height / 2.0));
                commentIdx++;
            }
        }

        if (ShowRulers)
            DrawRulers(ctx);
    }

    private void DrawRulers(DrawingContext ctx)
    {
        var bg = new SolidColorBrush(Color.FromRgb(20, 24, 32));
        var border = new Pen(new SolidColorBrush(Color.FromRgb(45, 53, 68)), 1);
        var tickPen = new Pen(new SolidColorBrush(Color.FromRgb(100, 116, 139)), 1);
        var textBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184));
        var tf = new Typeface("Inter", FontStyle.Normal, FontWeight.Normal);

        // Top horizontal ruler
        ctx.FillRectangle(bg, new Rect(RulerSize, 0, Math.Max(0, Bounds.Width - RulerSize), RulerSize));
        ctx.DrawLine(border, new Point(RulerSize, RulerSize), new Point(Bounds.Width, RulerSize));

        // Left vertical ruler
        ctx.FillRectangle(bg, new Rect(0, RulerSize, RulerSize, Math.Max(0, Bounds.Height - RulerSize)));
        ctx.DrawLine(border, new Point(RulerSize, RulerSize), new Point(RulerSize, Bounds.Height));

        // Corner square
        ctx.FillRectangle(new SolidColorBrush(Color.FromRgb(28, 33, 44)), new Rect(0, 0, RulerSize, RulerSize));
        ctx.DrawLine(border, new Point(0, RulerSize), new Point(RulerSize, RulerSize));
        ctx.DrawLine(border, new Point(RulerSize, 0), new Point(RulerSize, RulerSize));

        // Choose nice world tick spacing
        double[] candidates = [10, 20, 50, 100, 200, 500, 1000];
        var majorStep = candidates.FirstOrDefault(c => c * Zoom >= 48);
        if (majorStep <= 0) majorStep = 1000;
        var minorStep = majorStep / 5.0;

        var startWx = Math.Floor(ScreenToWorld(new Point(RulerSize, 0)).X / minorStep) * minorStep;
        var endWx = ScreenToWorld(new Point(Bounds.Width, 0)).X;
        for (var wx = startWx; wx <= endWx; wx += minorStep)
        {
            var sx = wx * Zoom + PanX;
            if (sx < RulerSize || sx > Bounds.Width) continue;
            var isMajor = Math.Abs(wx % majorStep) < 0.01 || Math.Abs(Math.Abs(wx % majorStep) - majorStep) < 0.01;
            ctx.DrawLine(tickPen, new Point(sx, isMajor ? 2 : 13), new Point(sx, RulerSize));
            if (isMajor)
            {
                var ft = new FormattedText(Math.Round(wx).ToString("0", CultureInfo.InvariantCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 9, textBrush);
                ctx.DrawText(ft, new Point(sx + 2, 1));
            }
        }

        var startWy = Math.Floor(ScreenToWorld(new Point(0, RulerSize)).Y / minorStep) * minorStep;
        var endWy = ScreenToWorld(new Point(0, Bounds.Height)).Y;
        for (var wy = startWy; wy <= endWy; wy += minorStep)
        {
            var sy = wy * Zoom + PanY;
            if (sy < RulerSize || sy > Bounds.Height) continue;
            var isMajor = Math.Abs(wy % majorStep) < 0.01 || Math.Abs(Math.Abs(wy % majorStep) - majorStep) < 0.01;
            ctx.DrawLine(tickPen, new Point(isMajor ? 2 : 13, sy), new Point(RulerSize, sy));
            if (isMajor)
            {
                var ft = new FormattedText(Math.Round(wy).ToString("0", CultureInfo.InvariantCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 8.5, textBrush);
                ctx.DrawText(ft, new Point(1, sy + 1));
            }
        }

        // Live cursor indicator ticks on rulers
        var curPen = new Pen(new SolidColorBrush(Color.FromRgb(79, 140, 255)), 1.5);
        if (_currentScreen.X >= RulerSize && _currentScreen.X <= Bounds.Width)
            ctx.DrawLine(curPen, new Point(_currentScreen.X, 0), new Point(_currentScreen.X, RulerSize));
        if (_currentScreen.Y >= RulerSize && _currentScreen.Y <= Bounds.Height)
            ctx.DrawLine(curPen, new Point(0, _currentScreen.Y), new Point(RulerSize, _currentScreen.Y));
    }

    private void DrawDotGrid(DrawingContext ctx)
    {
        var step = 16.0 * Zoom;
        while (step < 12) step *= 2;
        while (step > 64) step /= 2;

        var startX = ((PanX % step) + step) % step;
        var startY = ((PanY % step) + step) % step;
        var dotBrush = new SolidColorBrush(Color.FromArgb(42, 148, 163, 184));
        for (var x = startX; x < Bounds.Width; x += step)
        {
            for (var y = startY; y < Bounds.Height; y += step)
                ctx.FillRectangle(dotBrush, new Rect(x - 0.75, y - 0.75, 1.5, 1.5));
        }
    }

    private void DrawNode(DrawingContext ctx, DesignPage page, DesignNode n)
    {
        var rect = new Rect(n.X, n.Y, Math.Max(4, n.Width), Math.Max(4, n.Height));
        using var opacityState = ctx.PushOpacity(Math.Clamp(n.Opacity, 0, 1));
        using var rotState = Math.Abs(n.Rotation) > 0.01
            ? ctx.PushTransform(Matrix.CreateTranslation(-rect.Center.X, -rect.Center.Y) *
                                Matrix.CreateRotation(n.Rotation * Math.PI / 180.0) *
                                Matrix.CreateTranslation(rect.Center.X, rect.Center.Y))
            : default;

        IBrush? fillBrush = null;
        if (n.Kind != DesignNodeKind.Text && !string.IsNullOrWhiteSpace(n.FillHex) && !string.Equals(n.FillHex, "transparent", StringComparison.OrdinalIgnoreCase))
        {
            var c1 = ParseColor(n.FillHex, Color.FromRgb(30, 41, 59));
            if (!string.IsNullOrWhiteSpace(n.GradientEndHex))
            {
                var c2 = ParseColor(n.GradientEndHex, c1);
                if (n.GradientKind == DesignGradientKind.Radial)
                {
                    fillBrush = new RadialGradientBrush
                    {
                        Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                        GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                        RadiusX = new RelativeScalar(0.55, RelativeUnit.Relative),
                        RadiusY = new RelativeScalar(0.55, RelativeUnit.Relative),
                        GradientStops = [new GradientStop(c1, 0), new GradientStop(c2, 1)]
                    };
                }
                else
                {
                    var rad = n.GradientAngle * Math.PI / 180.0;
                    var sx = 0.5 - Math.Cos(rad) * 0.5;
                    var sy = 0.5 - Math.Sin(rad) * 0.5;
                    var ex = 0.5 + Math.Cos(rad) * 0.5;
                    var ey = 0.5 + Math.Sin(rad) * 0.5;
                    fillBrush = new LinearGradientBrush
                    {
                        StartPoint = new RelativePoint(sx, sy, RelativeUnit.Relative),
                        EndPoint = new RelativePoint(ex, ey, RelativeUnit.Relative),
                        GradientStops = [new GradientStop(c1, 0), new GradientStop(c2, 1)]
                    };
                }
            }
            else
            {
                fillBrush = new SolidColorBrush(c1);
            }
        }

        Pen? strokePen = null;
        if (n.StrokeWidth > 0 && !string.IsNullOrWhiteSpace(n.StrokeHex) && !string.Equals(n.StrokeHex, "transparent", StringComparison.OrdinalIgnoreCase))
        {
            IDashStyle? dash = n.StrokeDash switch
            {
                "Dashed" => new DashStyle([7, 4], 0),
                "Dotted" => new DashStyle([2, 3], 0),
                _ => null
            };
            strokePen = new Pen(new SolidColorBrush(ParseColor(n.StrokeHex, Color.FromRgb(79, 140, 255))), n.StrokeWidth, dash, PenLineCap.Round, PenLineJoin.Round);
        }

        // Multi-pass soft blurred drop shadow on ALL shapes
        if (n.HasShadow && (fillBrush is not null || n.Kind == DesignNodeKind.Image) && n.Kind != DesignNodeKind.Text)
        {
            var shBase = ParseColor(n.ShadowColorHex, Color.FromArgb(95, 0, 0, 0));
            var blur = Math.Clamp(n.ShadowBlur, 0, 48);
            var passes = blur > 1 ? 3 : 1;
            for (var pIdx = passes; pIdx >= 1; pIdx--)
            {
                var spread = blur * (pIdx / (double)passes) * 0.35;
                var passAlpha = (byte)Math.Clamp(shBase.A / (passes + 0.4), 8, 220);
                var shBrush = new SolidColorBrush(Color.FromArgb(passAlpha, shBase.R, shBase.G, shBase.B));
                using (ctx.PushTransform(Matrix.CreateTranslation(n.ShadowOffsetX, n.ShadowOffsetY)))
                {
                    DrawNodeShapeGeometry(ctx, n, rect.Inflate(spread), shBrush, null, isShadowPass: true);
                }
            }
        }

        DrawNodeShapeGeometry(ctx, n, rect, fillBrush, strokePen, isShadowPass: false);

        if (n.Kind == DesignNodeKind.Frame)
        {
            var badge = n.AutoLayout != AutoLayoutDirection.None ? $"{n.Name}  ·  Auto-Layout ({n.AutoLayout})" : n.Name;
            var ft = new FormattedText(badge, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(n.FontFamily, FontStyle.Normal, FontWeight.SemiBold), 12,
                new SolidColorBrush(Color.FromRgb(148, 163, 184)));
            ctx.DrawText(ft, new Point(rect.Left + 2, rect.Top - 20));
        }
        else if (n.Kind == DesignNodeKind.StickyNote)
        {
            const double fold = 14;
            var foldGeo = new StreamGeometry();
            using (var gc = foldGeo.Open())
            {
                gc.BeginFigure(new Point(rect.Right - fold, rect.Bottom), true);
                gc.LineTo(new Point(rect.Right, rect.Bottom - fold));
                gc.LineTo(new Point(rect.Right - fold, rect.Bottom - fold));
                gc.EndFigure(true);
            }
            ctx.DrawGeometry(new SolidColorBrush(Color.FromArgb(55, 0, 0, 0)), null, foldGeo);
        }

        // Draw node text
        if (!string.IsNullOrWhiteSpace(n.Text) && n.Kind != DesignNodeKind.Frame)
        {
            var tf = new Typeface(n.FontFamily, n.Italic ? FontStyle.Italic : FontStyle.Normal, n.Bold ? FontWeight.Bold : FontWeight.Normal);
            var ft = new FormattedText(n.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, Math.Max(8, n.FontSize),
                new SolidColorBrush(ParseColor(n.TextColorHex, Colors.White)))
            {
                MaxTextWidth = Math.Max(20, rect.Width - 18),
                TextAlignment = n.TextAlign switch
                {
                    "Left" => TextAlignment.Left,
                    "Right" => TextAlignment.Right,
                    _ => TextAlignment.Center
                }
            };
            var ty = rect.Center.Y - ft.Height / 2.0 + (n.Kind == DesignNodeKind.Cylinder ? 6 : 0);
            var tx = rect.Left + 9;
            ctx.DrawText(ft, new Point(tx, ty));
        }

        if (n.IsComponentMaster || !string.IsNullOrEmpty(n.MasterComponentId))
        {
            var badgeText = n.IsComponentMaster ? "❖ " + n.Name : "◇ " + n.Name;
            var ftBadge = new FormattedText(badgeText, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Inter", FontStyle.Normal, FontWeight.SemiBold), 10.5,
                new SolidColorBrush(Color.FromRgb(167, 139, 250)));
            ctx.DrawText(ftBadge, new Point(rect.Left + 2, rect.Top - (n.IsFrame ? 34 : 16)));
        }

        _ = page;
    }

    private void DrawNodeShapeGeometry(DrawingContext ctx, DesignNode n, Rect rect, IBrush? fillBrush, Pen? strokePen, bool isShadowPass = false)
    {
        switch (n.Kind)
        {
            case DesignNodeKind.Ellipse:
                ctx.DrawEllipse(fillBrush, strokePen, rect.Center, rect.Width / 2, rect.Height / 2);
                break;
            case DesignNodeKind.Document:
            {
                var waveH = Math.Min(14, rect.Height * 0.16);
                var geo = new StreamGeometry();
                using (var gc = geo.Open())
                {
                    gc.BeginFigure(new Point(rect.Left, rect.Top), true);
                    gc.LineTo(new Point(rect.Right, rect.Top));
                    gc.LineTo(new Point(rect.Right, rect.Bottom - waveH));
                    gc.QuadraticBezierTo(new Point(rect.Left + rect.Width * 0.75, rect.Bottom - waveH * 2.2), new Point(rect.Center.X, rect.Bottom - waveH));
                    gc.QuadraticBezierTo(new Point(rect.Left + rect.Width * 0.25, rect.Bottom + waveH * 0.3), new Point(rect.Left, rect.Bottom - waveH));
                    gc.EndFigure(true);
                }
                ctx.DrawGeometry(fillBrush, strokePen, geo);
                break;
            }
            case DesignNodeKind.Cloud:
            {
                var x = rect.X; var y = rect.Y; var w = rect.Width; var h = rect.Height;
                var geo = new StreamGeometry();
                using (var gc = geo.Open())
                {
                    gc.BeginFigure(new Point(x + w * 0.22, y + h * 0.88), true);
                    gc.CubicBezierTo(new Point(x + w * 0.04, y + h * 0.88), new Point(x + w * 0.02, y + h * 0.44), new Point(x + w * 0.20, y + h * 0.42));
                    gc.CubicBezierTo(new Point(x + w * 0.22, y + h * 0.10), new Point(x + w * 0.62, y + h * 0.06), new Point(x + w * 0.70, y + h * 0.34));
                    gc.CubicBezierTo(new Point(x + w * 0.96, y + h * 0.32), new Point(x + w * 0.98, y + h * 0.88), new Point(x + w * 0.78, y + h * 0.88));
                    gc.EndFigure(true);
                }
                ctx.DrawGeometry(fillBrush, strokePen, geo);
                break;
            }
            case DesignNodeKind.Diamond:
            {
                var geo = new StreamGeometry();
                using (var gc = geo.Open())
                {
                    gc.BeginFigure(new Point(rect.Center.X, rect.Top), true);
                    gc.LineTo(new Point(rect.Right, rect.Center.Y));
                    gc.LineTo(new Point(rect.Center.X, rect.Bottom));
                    gc.LineTo(new Point(rect.Left, rect.Center.Y));
                    gc.EndFigure(true);
                }
                ctx.DrawGeometry(fillBrush, strokePen, geo);
                break;
            }
            case DesignNodeKind.Parallelogram:
            {
                var skew = Math.Min(22, rect.Width * 0.16);
                var geo = new StreamGeometry();
                using (var gc = geo.Open())
                {
                    gc.BeginFigure(new Point(rect.Left + skew, rect.Top), true);
                    gc.LineTo(new Point(rect.Right, rect.Top));
                    gc.LineTo(new Point(rect.Right - skew, rect.Bottom));
                    gc.LineTo(new Point(rect.Left, rect.Bottom));
                    gc.EndFigure(true);
                }
                ctx.DrawGeometry(fillBrush, strokePen, geo);
                break;
            }
            case DesignNodeKind.Cylinder:
            {
                var ry = Math.Min(14, rect.Height * 0.18);
                var bodyRect = new Rect(rect.Left, rect.Top + ry, rect.Width, Math.Max(2, rect.Height - ry * 2));
                if (fillBrush is not null)
                {
                    ctx.FillRectangle(fillBrush, bodyRect);
                    ctx.DrawEllipse(fillBrush, null, new Point(rect.Center.X, rect.Bottom - ry), rect.Width / 2, ry);
                    ctx.DrawEllipse(fillBrush, null, new Point(rect.Center.X, rect.Top + ry), rect.Width / 2, ry);
                }
                if (strokePen is not null)
                {
                    ctx.DrawLine(strokePen, new Point(rect.Left, rect.Top + ry), new Point(rect.Left, rect.Bottom - ry));
                    ctx.DrawLine(strokePen, new Point(rect.Right, rect.Top + ry), new Point(rect.Right, rect.Bottom - ry));
                    ctx.DrawEllipse(null, strokePen, new Point(rect.Center.X, rect.Top + ry), rect.Width / 2, ry);
                    ctx.DrawEllipse(null, strokePen, new Point(rect.Center.X, rect.Bottom - ry), rect.Width / 2, ry);
                }
                break;
            }
            case DesignNodeKind.Path when n.BezierAnchors.Count >= 2:
            {
                var geo = BuildBezierStreamGeometry(rect.X, rect.Y, n.BezierAnchors, n.IsClosedPath);
                ctx.DrawGeometry(n.IsClosedPath ? fillBrush : null, strokePen ?? (fillBrush is null ? new Pen(Brushes.CornflowerBlue, 2) : null), geo);
                break;
            }
            case DesignNodeKind.Path when n.Points.Count >= 2:
            {
                var geo = new StreamGeometry();
                using (var gc = geo.Open())
                {
                    gc.BeginFigure(new Point(rect.X + n.Points[0].X, rect.Y + n.Points[0].Y), n.IsClosedPath);
                    for (var i = 1; i < n.Points.Count; i++)
                        gc.LineTo(new Point(rect.X + n.Points[i].X, rect.Y + n.Points[i].Y));
                    gc.EndFigure(n.IsClosedPath);
                }
                ctx.DrawGeometry(n.IsClosedPath ? fillBrush : null, strokePen ?? (fillBrush is null ? new Pen(Brushes.CornflowerBlue, 2) : null), geo);
                break;
            }
            case DesignNodeKind.Image when !string.IsNullOrEmpty(n.ImageBase64):
            {
                if (isShadowPass)
                {
                    ctx.DrawRectangle(fillBrush, null, rect);
                }
                else
                {
                    if (fillBrush is not null)
                        ctx.DrawRectangle(fillBrush, null, rect);
                    var bmp = GetOrDecodeImage(n.Id, n.ImageBase64);
                    if (bmp is not null)
                        ctx.DrawImage(bmp, rect);
                    if (strokePen is not null)
                        ctx.DrawRectangle(null, strokePen, rect);
                }
                break;
            }
            case DesignNodeKind.Text:
                break;
            default:
            {
                var radius = n.Kind == DesignNodeKind.Pill ? rect.Height / 2 : (n.Kind == DesignNodeKind.Cloud ? 24 : n.CornerRadius);
                ctx.DrawRectangle(fillBrush, strokePen, new RoundedRect(rect, radius));
                break;
            }
        }
    }

    private static StreamGeometry BuildBezierStreamGeometry(double originX, double originY, List<BezierAnchor> anchors, bool closed)
    {
        var geo = new StreamGeometry();
        if (anchors.Count < 2) return geo;
        using var gc = geo.Open();
        if (anchors.Any(a => a.IsSubPathStart))
            gc.SetFillRule(FillRule.EvenOdd);

        var contourStart = 0;
        for (var i = 0; i <= anchors.Count; i++)
        {
            var isBreak = i == anchors.Count || (i > contourStart && anchors[i].IsSubPathStart);
            if (!isBreak) continue;

            if (i - contourStart >= 2)
            {
                var first = anchors[contourStart];
                gc.BeginFigure(new Point(originX + first.X, originY + first.Y), closed);
                for (var j = contourStart + 1; j < i; j++)
                {
                    var prev = anchors[j - 1];
                    var cur = anchors[j];
                    if (DesignVectorEngine.IsStraightSegment(prev, cur))
                        gc.LineTo(new Point(originX + cur.X, originY + cur.Y));
                    else
                        gc.CubicBezierTo(
                            new Point(originX + prev.X + prev.OutDx, originY + prev.Y + prev.OutDy),
                            new Point(originX + cur.X + cur.InDx, originY + cur.Y + cur.InDy),
                            new Point(originX + cur.X, originY + cur.Y));
                }
                if (closed)
                {
                    var last = anchors[i - 1];
                    if (!DesignVectorEngine.IsStraightSegment(last, first))
                        gc.CubicBezierTo(
                            new Point(originX + last.X + last.OutDx, originY + last.Y + last.OutDy),
                            new Point(originX + first.X + first.InDx, originY + first.Y + first.InDy),
                            new Point(originX + first.X, originY + first.Y));
                }
                gc.EndFigure(closed);
            }
            contourStart = i;
        }
        return geo;
    }

    private static void DrawConnector(DrawingContext ctx, DesignPage page, DesignNode n)
    {
        var route = DesignLayoutEngine.ComputeConnectorRoute(page, n);
        if (route.Points.Count < 2) return;

        using var opacityState = ctx.PushOpacity(Math.Clamp(n.Opacity, 0, 1));
        var color = ParseColor(n.StrokeHex, Color.FromRgb(148, 163, 184));
        IDashStyle? dash = n.StrokeDash switch
        {
            "Dashed" => new DashStyle([7, 4], 0),
            "Dotted" => new DashStyle([2, 3], 0),
            _ => null
        };
        var pen = new Pen(new SolidColorBrush(color), Math.Max(1.2, n.StrokeWidth), dash, PenLineCap.Round, PenLineJoin.Round);
        var geo = new StreamGeometry();
        using (var gc = geo.Open())
        {
            gc.BeginFigure(ToAvPoint(route.Points[0]), false);
            for (var i = 1; i < route.Points.Count; i++)
                gc.LineTo(ToAvPoint(route.Points[i]));
        }
        ctx.DrawGeometry(null, pen, geo);

        if (n.EndArrow != ArrowHeadStyle.None)
            DrawArrow(ctx, ToAvPoint(route.Points[^1]), route.EndAngleRadians, n.EndArrow, color);
        if (n.StartArrow != ArrowHeadStyle.None)
            DrawArrow(ctx, ToAvPoint(route.Points[0]), route.StartAngleRadians, n.StartArrow, color);

        if (!string.IsNullOrWhiteSpace(n.Text))
        {
            var ft = new FormattedText(n.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(n.FontFamily, FontStyle.Normal, FontWeight.Medium), Math.Max(10, n.FontSize),
                new SolidColorBrush(ParseColor(n.TextColorHex, Colors.White)));
            var pill = new Rect(route.LabelPosition.X - ft.Width / 2 - 8, route.LabelPosition.Y - ft.Height / 2 - 3, ft.Width + 16, ft.Height + 6);
            ctx.DrawRectangle(new SolidColorBrush(ParseColor(page.BackgroundHex, Color.FromRgb(13, 17, 23))),
                new Pen(new SolidColorBrush(color), 1), new RoundedRect(pill, 6));
            ctx.DrawText(ft, new Point(route.LabelPosition.X - ft.Width / 2, route.LabelPosition.Y - ft.Height / 2));
        }
    }

    private static void DrawArrow(DrawingContext ctx, Point tip, double angle, ArrowHeadStyle style, Color color)
    {
        const double len = 11;
        const double spread = 0.45;
        var p1 = new Point(tip.X - len * Math.Cos(angle - spread), tip.Y - len * Math.Sin(angle - spread));
        var p2 = new Point(tip.X - len * Math.Cos(angle + spread), tip.Y - len * Math.Sin(angle + spread));
        var brush = new SolidColorBrush(color);

        if (style == ArrowHeadStyle.Circle)
        {
            ctx.DrawEllipse(brush, null, tip, 4.5, 4.5);
        }
        else if (style == ArrowHeadStyle.Diamond)
        {
            var back = new Point(tip.X - len * 1.45 * Math.Cos(angle), tip.Y - len * 1.45 * Math.Sin(angle));
            var mid1 = new Point(tip.X - len * 0.72 * Math.Cos(angle - spread), tip.Y - len * 0.72 * Math.Sin(angle - spread));
            var mid2 = new Point(tip.X - len * 0.72 * Math.Cos(angle + spread), tip.Y - len * 0.72 * Math.Sin(angle + spread));
            var geo = new StreamGeometry();
            using (var gc = geo.Open())
            {
                gc.BeginFigure(tip, true);
                gc.LineTo(mid1);
                gc.LineTo(back);
                gc.LineTo(mid2);
                gc.EndFigure(true);
            }
            ctx.DrawGeometry(brush, null, geo);
        }
        else if (style == ArrowHeadStyle.FilledArrow)
        {
            var geo = new StreamGeometry();
            using (var gc = geo.Open())
            {
                gc.BeginFigure(tip, true);
                gc.LineTo(p1);
                gc.LineTo(p2);
                gc.EndFigure(true);
            }
            ctx.DrawGeometry(brush, null, geo);
        }
        else
        {
            var pen = new Pen(brush, 2, null, PenLineCap.Round, PenLineJoin.Round);
            ctx.DrawLine(pen, p1, tip);
            ctx.DrawLine(pen, p2, tip);
        }
    }

    private void DrawSelectionOverlay(DrawingContext ctx, DesignPage page, DesignNode n)
    {
        var accent = new SolidColorBrush(Color.FromRgb(79, 140, 255));
        var pen = new Pen(accent, 1.5 / Zoom);

        if (n.IsConnector)
        {
            var route = DesignLayoutEngine.ComputeConnectorRoute(page, n);
            if (route.Points.Count >= 2)
            {
                var r = 5.0 / Zoom;
                ctx.DrawEllipse(Brushes.White, pen, ToAvPoint(route.Points[0]), r, r);
                ctx.DrawEllipse(Brushes.White, pen, ToAvPoint(route.Points[^1]), r, r);
            }
            return;
        }

        var rect = new Rect(n.X, n.Y, n.Width, n.Height);
        ctx.DrawRectangle(null, pen, rect);

        if (SelectedIds.Count == 1 && !n.IsLocked)
        {
            var hs = 7.0 / Zoom;
            foreach (var (_, pt) in GetResizeHandles(rect))
            {
                ctx.DrawRectangle(Brushes.White, pen, new Rect(pt.X - hs / 2, pt.Y - hs / 2, hs, hs));
            }
            // Top rotation handle
            var rotPt = new Point(rect.Center.X, rect.Top - 22 / Zoom);
            ctx.DrawLine(pen, new Point(rect.Center.X, rect.Top), rotPt);
            ctx.DrawEllipse(Brushes.White, pen, rotPt, 4.5 / Zoom, 4.5 / Zoom);

            // Live Bézier Anchor & Handle Editing Overlay for Vector Paths
            if (n.Kind == DesignNodeKind.Path && n.BezierAnchors.Count >= 2)
            {
                var hPen = new Pen(new SolidColorBrush(Color.FromRgb(56, 189, 248)), 1.0 / Zoom);
                var aSize = 6.5 / Zoom;
                foreach (var a in n.BezierAnchors)
                {
                    var ap = new Point(n.X + a.X, n.Y + a.Y);
                    if (Math.Abs(a.InDx) > 0.5 || Math.Abs(a.InDy) > 0.5)
                    {
                        var hip = new Point(ap.X + a.InDx, ap.Y + a.InDy);
                        ctx.DrawLine(hPen, ap, hip);
                        ctx.DrawEllipse(Brushes.White, hPen, hip, 3.5 / Zoom, 3.5 / Zoom);
                    }
                    if (Math.Abs(a.OutDx) > 0.5 || Math.Abs(a.OutDy) > 0.5)
                    {
                        var hop = new Point(ap.X + a.OutDx, ap.Y + a.OutDy);
                        ctx.DrawLine(hPen, ap, hop);
                        ctx.DrawEllipse(Brushes.White, hPen, hop, 3.5 / Zoom, 3.5 / Zoom);
                    }
                    ctx.DrawRectangle(new SolidColorBrush(Color.FromRgb(255, 255, 255)), pen, new Rect(ap.X - aSize / 2, ap.Y - aSize / 2, aSize, aSize));
                }
            }
        }
    }

    private void DrawAnchorPorts(DrawingContext ctx, DesignNode n)
    {
        var portBrush = new SolidColorBrush(Color.FromRgb(45, 212, 191));
        var pen = new Pen(Brushes.White, 1.2 / Zoom);
        var r = 4.5 / Zoom;
        foreach (var side in new[] { AnchorSide.Top, AnchorSide.Right, AnchorSide.Bottom, AnchorSide.Left })
        {
            var pt = ToAvPoint(DesignLayoutEngine.GetAnchorPoint(n, side));
            ctx.DrawEllipse(portBrush, pen, pt, r, r);
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var pos = e.GetPosition(this);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta))
        {
            var worldBefore = ScreenToWorld(pos);
            var factor = e.Delta.Y > 0 ? 1.12 : 1.0 / 1.12;
            Zoom = Math.Clamp(Zoom * factor, 0.1, 8.0);
            PanX = pos.X - worldBefore.X * Zoom;
            PanY = pos.Y - worldBefore.Y * Zoom;
            ViewportChanged?.Invoke();
            InvalidateVisual();
            e.Handled = true;
        }
        else
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                PanX += e.Delta.Y * 44;
            else
            {
                PanX += e.Delta.X * 44;
                PanY += e.Delta.Y * 44;
            }
            ViewportChanged?.Invoke();
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (Page is null) return;

        var props = e.GetCurrentPoint(this).Properties;
        var screen = e.GetPosition(this);
        var world = ScreenToWorld(screen);
        _dragStartScreen = screen;
        _dragStartWorld = world;
        _currentWorld = world;
        _activeGuides.Clear();

        if (props.IsMiddleButtonPressed || ActiveTool == DesignTool.Hand || _spacePan)
        {
            _mode = InteractionMode.Pan;
            _panStartX = PanX;
            _panStartY = PanY;
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        if (!props.IsLeftButtonPressed) return;

        // Drag from Top or Left Ruler to create a new Ruler Guide!
        if (ShowRulers && screen.Y <= RulerSize && screen.X > RulerSize)
        {
            _mode = InteractionMode.DragHGuide;
            _draggingGuideIndex = -1;
            _draggingGuideValue = Math.Round(world.Y);
            e.Pointer.Capture(this);
            InvalidateVisual();
            e.Handled = true;
            return;
        }
        if (ShowRulers && screen.X <= RulerSize && screen.Y > RulerSize)
        {
            _mode = InteractionMode.DragVGuide;
            _draggingGuideIndex = -1;
            _draggingGuideValue = Math.Round(world.X);
            e.Pointer.Capture(this);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        // Eyedropper Tool (I): sample fill color from clicked node or canvas background
        if (ActiveTool == DesignTool.Eyedropper)
        {
            var sampledNode = HitTestNode(world);
            var hex = sampledNode is not null && !string.IsNullOrWhiteSpace(sampledNode.FillHex) && !string.Equals(sampledNode.FillHex, "transparent", StringComparison.OrdinalIgnoreCase)
                ? sampledNode.FillHex
                : Page.BackgroundHex;
            ColorSampled?.Invoke(hex);
            SetToolAndNotify(DesignTool.Select);
            e.Handled = true;
            return;
        }

        // True Vector Pen Tool (Bézier anchor placement & handle pull)
        if (ActiveTool == DesignTool.Pen)
        {
            if (_penAnchors.Count >= 3 && Distance(world, new Point(_penAnchors[0].X, _penAnchors[0].Y)) <= 10.0 / Zoom)
            {
                CommitPenPath(closed: true);
                e.Handled = true;
                return;
            }
            _penAnchors.Add(new BezierAnchor(Math.Round(world.X, 1), Math.Round(world.Y, 1)));
            _mode = InteractionMode.DrawPenHandle;
            e.Pointer.Capture(this);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        // Double-click -> Inline text edit
        if (e.ClickCount == 2)
        {
            var hit = HitTestNode(world);
            if (hit is not null && !hit.IsLocked)
            {
                SelectedIds.Clear();
                SelectedIds.Add(hit.Id);
                SelectionChanged?.Invoke();
                InlineEditRequested?.Invoke(hit);
                e.Handled = true;
                return;
            }
        }

        // Comment Pin Tool or click existing comment pin
        foreach (var c in Page.Comments)
        {
            if (Distance(world, new Point(c.X, c.Y)) <= 14.0 / Zoom)
            {
                CommentPinClicked?.Invoke(c.Id);
                e.Handled = true;
                return;
            }
        }
        if (ActiveTool == DesignTool.Comment)
        {
            CommentPinPlaced?.Invoke(world);
            SetToolAndNotify(DesignTool.Select);
            e.Handled = true;
            return;
        }

        // Drawing tools
        if (ActiveTool == DesignTool.Connector)
        {
            _connectorStart = HitTestAnchorPort(world);
            if (_connectorStart is null && HitTestNode(world) is { IsConnector: false, IsFrame: false } hitNode)
                _connectorStart = (hitNode.Id, AnchorSide.Auto);
            _mode = InteractionMode.DrawConnector;
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        if (ActiveTool == DesignTool.Pencil)
        {
            _pencilPoints.Clear();
            _pencilPoints.Add(new DesignPoint(world.X, world.Y));
            _mode = InteractionMode.DrawPencil;
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        if (ActiveTool is DesignTool.Frame or DesignTool.Rectangle or DesignTool.Ellipse or DesignTool.Diamond or DesignTool.Text or DesignTool.Sticky)
        {
            _mode = InteractionMode.DrawShape;
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        // Select Tool: check anchor port drag to start connector directly!
        if (HitTestAnchorPort(world) is { } portHit)
        {
            _connectorStart = portHit;
            _mode = InteractionMode.DrawConnector;
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        // Check Connector endpoint drag handles
        if (SelectedIds.Count == 1 && FindNode(SelectedIds.First()) is { IsConnector: true, IsLocked: false } selConn)
        {
            var route = DesignLayoutEngine.ComputeConnectorRoute(Page, selConn);
            if (route.Points.Count >= 2)
            {
                var tol = 10.0 / Zoom;
                if (Distance(world, ToAvPoint(route.Points[0])) <= tol)
                {
                    _mode = InteractionMode.DragConnectorStart;
                    _draggingConnectorId = selConn.Id;
                    _initialConnectorState = (selConn.X, selConn.Y, selConn.EndX, selConn.EndY, selConn.SourceNodeId, selConn.SourceSide, selConn.TargetNodeId, selConn.TargetSide);
                    e.Pointer.Capture(this);
                    e.Handled = true;
                    return;
                }
                if (Distance(world, ToAvPoint(route.Points[^1])) <= tol)
                {
                    _mode = InteractionMode.DragConnectorEnd;
                    _draggingConnectorId = selConn.Id;
                    _initialConnectorState = (selConn.X, selConn.Y, selConn.EndX, selConn.EndY, selConn.SourceNodeId, selConn.SourceSide, selConn.TargetNodeId, selConn.TargetSide);
                    e.Pointer.Capture(this);
                    e.Handled = true;
                    return;
                }
            }
        }

        // Check Resize / Rotate / Bézier Anchor handles of single selected node
        if (SelectedIds.Count == 1 && FindNode(SelectedIds.First()) is { IsConnector: false, IsLocked: false } sel)
        {
            if (sel.Kind == DesignNodeKind.Path && sel.BezierAnchors.Count >= 2)
            {
                var hTol = 8.0 / Zoom;
                for (var i = 0; i < sel.BezierAnchors.Count; i++)
                {
                    var a = sel.BezierAnchors[i];
                    var ap = new Point(sel.X + a.X, sel.Y + a.Y);
                    var hip = new Point(ap.X + a.InDx, ap.Y + a.InDy);
                    var hop = new Point(ap.X + a.OutDx, ap.Y + a.OutDy);

                    if ((Math.Abs(a.InDx) > 0.5 || Math.Abs(a.InDy) > 0.5) && Distance(world, hip) <= hTol)
                    {
                        _mode = InteractionMode.DragBezierInHandle;
                        _editingBezierNodeId = sel.Id;
                        _editingBezierIndex = i;
                        _initialBezierAnchors = sel.BezierAnchors.ToList();
                        e.Pointer.Capture(this);
                        e.Handled = true;
                        return;
                    }
                    if ((Math.Abs(a.OutDx) > 0.5 || Math.Abs(a.OutDy) > 0.5) && Distance(world, hop) <= hTol)
                    {
                        _mode = InteractionMode.DragBezierOutHandle;
                        _editingBezierNodeId = sel.Id;
                        _editingBezierIndex = i;
                        _initialBezierAnchors = sel.BezierAnchors.ToList();
                        e.Pointer.Capture(this);
                        e.Handled = true;
                        return;
                    }
                    if (Distance(world, ap) <= hTol)
                    {
                        _mode = InteractionMode.DragBezierAnchor;
                        _editingBezierNodeId = sel.Id;
                        _editingBezierIndex = i;
                        _initialBezierAnchors = sel.BezierAnchors.ToList();
                        e.Pointer.Capture(this);
                        e.Handled = true;
                        return;
                    }
                }
            }

            var rect = new Rect(sel.X, sel.Y, sel.Width, sel.Height);
            var rotPt = new Point(rect.Center.X, rect.Top - 22 / Zoom);
            if (Distance(world, rotPt) <= 10 / Zoom)
            {
                _mode = InteractionMode.Rotate;
                CaptureInitialBounds([sel]);
                e.Pointer.Capture(this);
                e.Handled = true;
                return;
            }

            foreach (var (name, pt) in GetResizeHandles(rect))
            {
                if (Distance(world, pt) <= 9 / Zoom)
                {
                    _mode = InteractionMode.Resize;
                    _resizeHandle = name;
                    CaptureInitialBounds([sel]);
                    e.Pointer.Capture(this);
                    e.Handled = true;
                    return;
                }
            }
        }

        var clicked = HitTestNode(world);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (clicked is not null)
        {
            if (shift)
            {
                if (!SelectedIds.Remove(clicked.Id))
                    SelectedIds.Add(clicked.Id);
            }
            else if (!SelectedIds.Contains(clicked.Id))
            {
                SelectedIds.Clear();
                SelectedIds.Add(clicked.Id);
                // Select whole group if grouped
                if (!string.IsNullOrEmpty(clicked.GroupId))
                {
                    foreach (var sibling in Page.Nodes.Where(n => string.Equals(n.GroupId, clicked.GroupId, StringComparison.Ordinal)))
                        SelectedIds.Add(sibling.Id);
                }
            }

            SelectionChanged?.Invoke();
            if (!clicked.IsLocked && !clicked.IsConnector)
            {
                _mode = InteractionMode.Move;
                var movingNodes = Page.Nodes.Where(n => SelectedIds.Contains(n.Id) && !n.IsLocked && !n.IsConnector).ToList();
                // Moving a Frame also moves its contained / parented child layers
                var framesMoving = movingNodes.Where(n => n.IsFrame).ToList();
                if (framesMoving.Count > 0)
                {
                    var movingSet = movingNodes.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
                    foreach (var frame in framesMoving)
                    {
                        var frameRect = new Rect(frame.X, frame.Y, frame.Width, frame.Height);
                        foreach (var child in Page.Nodes.Where(n => !n.IsFrame && !n.IsConnector && !n.IsLocked && !movingSet.Contains(n.Id)))
                        {
                            var center = new Point(child.X + child.Width / 2.0, child.Y + child.Height / 2.0);
                            if (string.Equals(child.ParentId, frame.Id, StringComparison.Ordinal) || frameRect.Contains(center))
                            {
                                movingNodes.Add(child);
                                movingSet.Add(child.Id);
                            }
                        }
                    }
                }
                CaptureInitialBounds(movingNodes);
                e.Pointer.Capture(this);
            }
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        // Hit-test existing Ruler Guides to reposition or drag off to delete
        if (ShowRulers && ActiveTool == DesignTool.Select)
        {
            var gTol = 5.0 / Zoom;
            for (var i = 0; i < Page.VerticalGuides.Count; i++)
            {
                if (Math.Abs(world.X - Page.VerticalGuides[i]) <= gTol)
                {
                    _mode = InteractionMode.DragVGuide;
                    _draggingGuideIndex = i;
                    _draggingGuideValue = Page.VerticalGuides[i];
                    e.Pointer.Capture(this);
                    e.Handled = true;
                    return;
                }
            }
            for (var i = 0; i < Page.HorizontalGuides.Count; i++)
            {
                if (Math.Abs(world.Y - Page.HorizontalGuides[i]) <= gTol)
                {
                    _mode = InteractionMode.DragHGuide;
                    _draggingGuideIndex = i;
                    _draggingGuideValue = Page.HorizontalGuides[i];
                    e.Pointer.Capture(this);
                    e.Handled = true;
                    return;
                }
            }
        }

        // Empty canvas click -> Marquee selection
        if (!shift)
        {
            SelectedIds.Clear();
            SelectionChanged?.Invoke();
        }
        _mode = InteractionMode.Marquee;
        e.Pointer.Capture(this);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (Page is null) return;

        var screen = e.GetPosition(this);
        var world = ScreenToWorld(screen);
        _currentScreen = screen;
        _currentWorld = world;
        _altHeld = e.KeyModifiers.HasFlag(KeyModifiers.Alt);

        if (_mode == InteractionMode.None)
        {
            var hovered = HitTestNode(world);
            var nextHover = hovered is { IsConnector: false } ? hovered.Id : null;
            if (!string.Equals(_hoveredNodeId, nextHover, StringComparison.Ordinal) || ShowRulers || _altHeld || _penAnchors.Count > 0)
            {
                _hoveredNodeId = nextHover;
                InvalidateVisual();
            }
            return;
        }

        if (_mode == InteractionMode.DragVGuide)
        {
            _draggingGuideValue = Math.Round(world.X);
            InvalidateVisual();
            return;
        }
        if (_mode == InteractionMode.DragHGuide)
        {
            _draggingGuideValue = Math.Round(world.Y);
            InvalidateVisual();
            return;
        }

        if (_mode == InteractionMode.DrawPenHandle && _penAnchors.Count > 0)
        {
            var idx = _penAnchors.Count - 1;
            var a = _penAnchors[idx];
            var dx = world.X - a.X;
            var dy = world.Y - a.Y;
            if (Math.Sqrt(dx * dx + dy * dy) >= 3 / Zoom)
                _penAnchors[idx] = a with { OutDx = dx, OutDy = dy, InDx = -dx, InDy = -dy };
            InvalidateVisual();
            return;
        }

        if (_mode is InteractionMode.DragBezierAnchor or InteractionMode.DragBezierInHandle or InteractionMode.DragBezierOutHandle &&
            _editingBezierNodeId is not null && FindNode(_editingBezierNodeId) is { } bNode &&
            _editingBezierIndex >= 0 && _editingBezierIndex < bNode.BezierAnchors.Count)
        {
            var cur = bNode.BezierAnchors[_editingBezierIndex];
            var rx = world.X - bNode.X;
            var ry = world.Y - bNode.Y;
            if (_mode == InteractionMode.DragBezierAnchor)
                bNode.BezierAnchors[_editingBezierIndex] = cur with { X = Math.Round(rx, 1), Y = Math.Round(ry, 1) };
            else if (_mode == InteractionMode.DragBezierInHandle)
                bNode.BezierAnchors[_editingBezierIndex] = cur with { InDx = Math.Round(rx - cur.X, 1), InDy = Math.Round(ry - cur.Y, 1) };
            else
                bNode.BezierAnchors[_editingBezierIndex] = cur with { OutDx = Math.Round(rx - cur.X, 1), OutDy = Math.Round(ry - cur.Y, 1) };
            InvalidateVisual();
            return;
        }

        if (_mode == InteractionMode.Pan)
        {
            PanX = _panStartX + (screen.X - _dragStartScreen.X);
            PanY = _panStartY + (screen.Y - _dragStartScreen.Y);
            ViewportChanged?.Invoke();
            InvalidateVisual();
            return;
        }

        if (_mode == InteractionMode.Move)
        {
            var dx = world.X - _dragStartWorld.X;
            var dy = world.Y - _dragStartWorld.Y;
            _activeGuides.Clear();

            if (_initialBounds.Count == 1)
            {
                var id = _initialBounds.Keys.First();
                if (FindNode(id) is { } n)
                {
                    var init = _initialBounds[id];
                    var (sx, sy, guides) = DesignLayoutEngine.ComputeSnap(Page, n, init.X + dx, init.Y + dy, SnapToGrid);
                    n.X = sx;
                    n.Y = sy;
                    _activeGuides.AddRange(guides);
                }
            }
            else
            {
                foreach (var (id, init) in _initialBounds)
                {
                    if (FindNode(id) is { } n)
                    {
                        n.X = init.X + dx;
                        n.Y = init.Y + dy;
                    }
                }
            }
            InvalidateVisual();
            return;
        }

        if (_mode is InteractionMode.DragConnectorStart or InteractionMode.DragConnectorEnd && _draggingConnectorId is not null)
        {
            if (FindNode(_draggingConnectorId) is { } conn)
            {
                var port = HitTestAnchorPort(world);
                if (port is null && HitTestNode(world) is { IsConnector: false, IsFrame: false } hitNode)
                    port = (hitNode.Id, AnchorSide.Auto);

                if (_mode == InteractionMode.DragConnectorStart)
                {
                    conn.SourceNodeId = port?.NodeId;
                    conn.SourceSide = port?.Side ?? AnchorSide.Auto;
                    conn.X = Math.Round(world.X);
                    conn.Y = Math.Round(world.Y);
                }
                else
                {
                    conn.TargetNodeId = port?.NodeId;
                    conn.TargetSide = port?.Side ?? AnchorSide.Auto;
                    conn.EndX = Math.Round(world.X);
                    conn.EndY = Math.Round(world.Y);
                }
            }
            InvalidateVisual();
            return;
        }

        if (_mode == InteractionMode.Resize && _resizeHandle is not null && _initialBounds.Count == 1)
        {
            var id = _initialBounds.Keys.First();
            if (FindNode(id) is { } n)
            {
                var init = _initialBounds[id];
                var dx = world.X - _dragStartWorld.X;
                var dy = world.Y - _dragStartWorld.Y;
                double x = init.X, y = init.Y, w = init.W, h = init.H;
                if (_resizeHandle.Contains('W')) { x += dx; w -= dx; }
                if (_resizeHandle.Contains('E')) { w += dx; }
                if (_resizeHandle.Contains('N')) { y += dy; h -= dy; }
                if (_resizeHandle.Contains('S')) { h += dy; }
                if (w < 24) { if (_resizeHandle.Contains('W')) x -= (24 - w); w = 24; }
                if (h < 20) { if (_resizeHandle.Contains('N')) y -= (20 - h); h = 20; }
                n.X = Math.Round(x);
                n.Y = Math.Round(y);
                n.Width = Math.Round(w);
                n.Height = Math.Round(h);
                if (n.Kind == DesignNodeKind.Path && init.W > 1 && init.H > 1)
                {
                    var sx = n.Width / init.W;
                    var sy = n.Height / init.H;
                    if (init.Pts is { Count: >= 2 } origPts)
                        n.Points = origPts.Select(pt => new DesignPoint(pt.X * sx, pt.Y * sy)).ToList();
                    if (init.Anchors is { Count: >= 2 } origAnchors)
                        n.BezierAnchors = origAnchors.Select(a => new BezierAnchor(a.X * sx, a.Y * sy, a.InDx * sx, a.InDy * sy, a.OutDx * sx, a.OutDy * sy, a.IsSubPathStart)).ToList();
                }
                if (n.IsFrame && n.AutoLayout != AutoLayoutDirection.None)
                    DesignLayoutEngine.ApplyAutoLayout(Page, n);
            }
            InvalidateVisual();
            return;
        }

        if (_mode == InteractionMode.Rotate && _initialBounds.Count == 1)
        {
            var id = _initialBounds.Keys.First();
            if (FindNode(id) is { } n)
            {
                var cx = n.X + n.Width / 2.0;
                var cy = n.Y + n.Height / 2.0;
                var deg = Math.Atan2(world.Y - cy, world.X - cx) * 180.0 / Math.PI + 90.0;
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                    deg = Math.Round(deg / 15.0) * 15.0;
                n.Rotation = Math.Round(deg, 1);
            }
            InvalidateVisual();
            return;
        }

        if (_mode == InteractionMode.DrawPencil)
        {
            if (_pencilPoints.Count == 0 || Distance(world, new Point(_pencilPoints[^1].X, _pencilPoints[^1].Y)) >= 4 / Zoom)
                _pencilPoints.Add(new DesignPoint(world.X, world.Y));
            InvalidateVisual();
            return;
        }

        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_mode == InteractionMode.None || Page is null) return;

        var finishedMode = _mode;
        _mode = InteractionMode.None;
        _activeGuides.Clear();
        e.Pointer.Capture(null);

        if (finishedMode is InteractionMode.DragVGuide or InteractionMode.DragHGuide)
        {
            var releaseScreen = e.GetPosition(this);
            var remove = finishedMode == InteractionMode.DragVGuide ? releaseScreen.X <= RulerSize : releaseScreen.Y <= RulerSize;
            var gIdx = _draggingGuideIndex;
            var gVal = _draggingGuideValue;
            var pageId = Page.Id;
            CommitMutation?.Invoke(remove ? "Remove Guide" : (gIdx < 0 ? "Add Ruler Guide" : "Move Ruler Guide"), doc =>
            {
                var p = doc.Pages.FirstOrDefault(x => x.Id == pageId);
                if (p is null) return;
                var list = finishedMode == InteractionMode.DragVGuide ? p.VerticalGuides : p.HorizontalGuides;
                if (remove)
                {
                    if (gIdx >= 0 && gIdx < list.Count) list.RemoveAt(gIdx);
                }
                else if (gIdx >= 0 && gIdx < list.Count)
                {
                    list[gIdx] = gVal;
                }
                else
                {
                    list.Add(gVal);
                }
            });
            _draggingGuideIndex = -1;
            InvalidateVisual();
            return;
        }

        if (finishedMode == InteractionMode.DrawPenHandle)
        {
            InvalidateVisual();
            return;
        }

        if (finishedMode is InteractionMode.DragBezierAnchor or InteractionMode.DragBezierInHandle or InteractionMode.DragBezierOutHandle &&
            _editingBezierNodeId is { } bNodeId && _initialBezierAnchors is { } initAnchors)
        {
            if (FindNode(bNodeId) is { } bNode)
            {
                var finalAnchors = bNode.BezierAnchors.ToList();
                bNode.BezierAnchors = initAnchors.ToList();
                var minAx = finalAnchors.Min(a => a.X);
                var minAy = finalAnchors.Min(a => a.Y);
                var maxAx = finalAnchors.Max(a => a.X);
                var maxAy = finalAnchors.Max(a => a.Y);
                var normalized = finalAnchors
                    .Select(a => a with { X = Math.Round(a.X - minAx, 1), Y = Math.Round(a.Y - minAy, 1) })
                    .ToList();
                var pageId = Page.Id;
                CommitMutation?.Invoke("Edit Vector Path", doc =>
                {
                    var target = doc.Pages.FirstOrDefault(p => p.Id == pageId)?.Nodes.FirstOrDefault(n => n.Id == bNodeId);
                    if (target is null) return;
                    target.X = Math.Round(target.X + minAx, 1);
                    target.Y = Math.Round(target.Y + minAy, 1);
                    target.Width = Math.Max(4, Math.Round(maxAx - minAx, 1));
                    target.Height = Math.Max(4, Math.Round(maxAy - minAy, 1));
                    target.BezierAnchors = normalized.ToList();
                    target.Points = normalized.Select(a => new DesignPoint(a.X, a.Y)).ToList();
                });
                SelectionChanged?.Invoke();
            }
            _editingBezierNodeId = null;
            _editingBezierIndex = -1;
            _initialBezierAnchors = null;
            InvalidateVisual();
            return;
        }

        if (finishedMode is InteractionMode.DragConnectorStart or InteractionMode.DragConnectorEnd &&
            _draggingConnectorId is { } connId && _initialConnectorState is { } initConn)
        {
            var conn = FindNode(connId);
            if (conn is not null)
            {
                var finalState = (conn.X, conn.Y, conn.EndX, conn.EndY, conn.SourceNodeId, conn.SourceSide, conn.TargetNodeId, conn.TargetSide);
                // Restore initial state before CommitMutation so undo captures Before cleanly
                conn.X = initConn.X; conn.Y = initConn.Y; conn.EndX = initConn.EndX; conn.EndY = initConn.EndY;
                conn.SourceNodeId = initConn.SrcId; conn.SourceSide = initConn.SrcSide;
                conn.TargetNodeId = initConn.DstId; conn.TargetSide = initConn.DstSide;

                var pageId = Page.Id;
                CommitMutation?.Invoke("Reconnect Connector", doc =>
                {
                    var c = doc.Pages.FirstOrDefault(p => p.Id == pageId)?.Nodes.FirstOrDefault(x => x.Id == connId);
                    if (c is null) return;
                    c.X = finalState.X; c.Y = finalState.Y; c.EndX = finalState.EndX; c.EndY = finalState.EndY;
                    c.SourceNodeId = finalState.SourceNodeId; c.SourceSide = finalState.SourceSide;
                    c.TargetNodeId = finalState.TargetNodeId; c.TargetSide = finalState.TargetSide;
                });
            }
            _draggingConnectorId = null;
            _initialConnectorState = null;
            SelectionChanged?.Invoke();
            InvalidateVisual();
            return;
        }

        if (finishedMode is InteractionMode.Move or InteractionMode.Resize or InteractionMode.Rotate)
        {
            // Snapshot changes back through undo history
            var capturedFinal = _initialBounds.Keys
                .Select(FindNode)
                .Where(n => n is not null)
                .ToDictionary(n => n!.Id, n => (
                    n!.X, n.Y, n.Width, n.Height, n.Rotation,
                    Pts: n.Kind == DesignNodeKind.Path ? n.Points.ToList() : null,
                    Anchors: n.Kind == DesignNodeKind.Path ? n.BezierAnchors.ToList() : null), StringComparer.Ordinal);

            // Restore initial before calling CommitMutation so Before snapshot is accurate!
            var moved = false;
            foreach (var (id, init) in _initialBounds)
            {
                if (FindNode(id) is { } n && capturedFinal.TryGetValue(id, out var fin))
                {
                    if (Math.Abs(fin.X - init.X) > 0.5 || Math.Abs(fin.Y - init.Y) > 0.5 ||
                        Math.Abs(fin.Width - init.W) > 0.5 || Math.Abs(fin.Height - init.H) > 0.5 ||
                        Math.Abs(fin.Rotation - init.Rot) > 0.1)
                    {
                        moved = true;
                    }
                    n.X = init.X; n.Y = init.Y; n.Width = init.W; n.Height = init.H; n.Rotation = init.Rot;
                    if (init.Pts is not null) n.Points = init.Pts.ToList();
                    if (init.Anchors is not null) n.BezierAnchors = init.Anchors.ToList();
                }
            }

            if (moved)
            {
                var pageId = Page.Id;
                CommitMutation?.Invoke(finishedMode.ToString(), doc =>
                {
                    var p = doc.Pages.FirstOrDefault(x => x.Id == pageId);
                    if (p is null) return;
                    foreach (var (id, fin) in capturedFinal)
                    {
                        var node = p.Nodes.FirstOrDefault(x => x.Id == id);
                        if (node is null) continue;
                        node.X = fin.X; node.Y = fin.Y; node.Width = fin.Width; node.Height = fin.Height; node.Rotation = fin.Rotation;
                        if (fin.Pts is not null) node.Points = fin.Pts.ToList();
                        if (fin.Anchors is not null) node.BezierAnchors = fin.Anchors.ToList();
                        if (node.IsFrame && node.AutoLayout != AutoLayoutDirection.None)
                            DesignLayoutEngine.ApplyAutoLayout(p, node);
                    }
                });
            }
            SelectionChanged?.Invoke();
            InvalidateVisual();
            return;
        }

        if (finishedMode == InteractionMode.DrawShape)
        {
            var r = MakeRect(_dragStartWorld, _currentWorld);
            var w = r.Width < 12 ? (ActiveTool == DesignTool.Frame ? 360 : 160) : Math.Round(r.Width);
            var h = r.Height < 12 ? (ActiveTool == DesignTool.Frame ? 480 : ActiveTool == DesignTool.Sticky ? 130 : 76) : Math.Round(r.Height);
            var x = Math.Round(r.X);
            var y = Math.Round(r.Y);
            var tool = ActiveTool;
            var newNode = CreateNodeForTool(tool, x, y, w, h);
            var pageId = Page.Id;
            CommitMutation?.Invoke($"Add {newNode.Kind}", doc =>
            {
                var p = doc.Pages.FirstOrDefault(pg => pg.Id == pageId);
                p?.Nodes.Add(newNode.Clone());
            });
            SelectedIds.Clear();
            SelectedIds.Add(newNode.Id);
            SetToolAndNotify(DesignTool.Select);
            SelectionChanged?.Invoke();
            InvalidateVisual();
            return;
        }

        if (finishedMode == InteractionMode.DrawConnector)
        {
            var endPort = HitTestAnchorPort(_currentWorld);
            if (endPort is null && HitTestNode(_currentWorld) is { IsConnector: false, IsFrame: false } endHit &&
                !string.Equals(endHit.Id, _connectorStart?.NodeId, StringComparison.Ordinal))
            {
                endPort = (endHit.Id, AnchorSide.Auto);
            }

            if (Distance(_dragStartWorld, _currentWorld) > 12 || (_connectorStart is not null && endPort is not null))
            {
                var conn = new DesignNode
                {
                    Name = "Connector",
                    Kind = DesignNodeKind.Connector,
                    X = Math.Round(_dragStartWorld.X),
                    Y = Math.Round(_dragStartWorld.Y),
                    EndX = Math.Round(_currentWorld.X),
                    EndY = Math.Round(_currentWorld.Y),
                    SourceNodeId = _connectorStart?.NodeId,
                    SourceSide = _connectorStart?.Side ?? AnchorSide.Auto,
                    TargetNodeId = endPort?.NodeId,
                    TargetSide = endPort?.Side ?? AnchorSide.Auto,
                    StrokeHex = "#2DD4BF",
                    StrokeWidth = 2,
                    Routing = ConnectorRouting.Orthogonal,
                    EndArrow = ArrowHeadStyle.FilledArrow
                };
                var pageId = Page.Id;
                CommitMutation?.Invoke("Add Connector", doc =>
                {
                    var p = doc.Pages.FirstOrDefault(pg => pg.Id == pageId);
                    p?.Nodes.Add(conn.Clone());
                });
                SelectedIds.Clear();
                SelectedIds.Add(conn.Id);
                SetToolAndNotify(DesignTool.Select);
                SelectionChanged?.Invoke();
            }
            _connectorStart = null;
            InvalidateVisual();
            return;
        }

        if (finishedMode == InteractionMode.DrawPencil && _pencilPoints.Count >= 2)
        {
            var minX = _pencilPoints.Min(p => p.X);
            var minY = _pencilPoints.Min(p => p.Y);
            var maxX = _pencilPoints.Max(p => p.X);
            var maxY = _pencilPoints.Max(p => p.Y);
            var pathNode = new DesignNode
            {
                Name = "Vector Path",
                Kind = DesignNodeKind.Path,
                X = Math.Round(minX),
                Y = Math.Round(minY),
                Width = Math.Max(16, Math.Round(maxX - minX)),
                Height = Math.Max(16, Math.Round(maxY - minY)),
                FillHex = "transparent",
                StrokeHex = "#4F8CFF",
                StrokeWidth = 2.5,
                Points = _pencilPoints.Select(p => new DesignPoint(p.X - minX, p.Y - minY)).ToList()
            };
            var pageId = Page.Id;
            CommitMutation?.Invoke("Draw Path", doc =>
            {
                var p = doc.Pages.FirstOrDefault(pg => pg.Id == pageId);
                p?.Nodes.Add(pathNode.Clone());
            });
            SelectedIds.Clear();
            SelectedIds.Add(pathNode.Id);
            _pencilPoints.Clear();
            SelectionChanged?.Invoke();
            InvalidateVisual();
            return;
        }

        if (finishedMode == InteractionMode.Marquee)
        {
            var r = MakeRect(_dragStartWorld, _currentWorld);
            if (r.Width > 4 && r.Height > 4)
            {
                foreach (var n in Page.Nodes.Where(x => x.IsVisible && !x.IsConnector && !x.IsFrame))
                {
                    var nr = new Rect(n.X, n.Y, n.Width, n.Height);
                    if (r.Intersects(nr))
                        SelectedIds.Add(n.Id);
                }
                SelectionChanged?.Invoke();
            }
            InvalidateVisual();
        }
    }

    public void SetSpacePan(bool active) => _spacePan = active;

    public void SetAltMeasure(bool active)
    {
        if (_altHeld == active) return;
        _altHeld = active;
        InvalidateVisual();
    }

    public bool HasActivePenPath => _penAnchors.Count > 0;

    public void CommitPenPath(bool closed)
    {
        if (Page is null || _penAnchors.Count < 2)
        {
            _penAnchors.Clear();
            InvalidateVisual();
            return;
        }
        var minX = _penAnchors.Min(a => a.X);
        var minY = _penAnchors.Min(a => a.Y);
        var maxX = _penAnchors.Max(a => a.X);
        var maxY = _penAnchors.Max(a => a.Y);
        var normalized = _penAnchors.Select(a => a with { X = a.X - minX, Y = a.Y - minY }).ToList();
        var pathNode = new DesignNode
        {
            Name = "Bézier Vector",
            Kind = DesignNodeKind.Path,
            X = Math.Round(minX, 1),
            Y = Math.Round(minY, 1),
            Width = Math.Max(16, Math.Round(maxX - minX, 1)),
            Height = Math.Max(16, Math.Round(maxY - minY, 1)),
            FillHex = closed ? "#1E293B" : "transparent",
            StrokeHex = "#4F8CFF",
            StrokeWidth = 2.25,
            IsClosedPath = closed,
            BezierAnchors = normalized,
            Points = normalized.Select(a => new DesignPoint(a.X, a.Y)).ToList()
        };
        var pageId = Page.Id;
        _penAnchors.Clear();
        CommitMutation?.Invoke("Draw Vector Path", doc =>
        {
            doc.Pages.FirstOrDefault(p => p.Id == pageId)?.Nodes.Add(pathNode.Clone());
        });
        SelectedIds.Clear();
        SelectedIds.Add(pathNode.Id);
        SetToolAndNotify(DesignTool.Select);
        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    public void CancelPenPath()
    {
        if (_penAnchors.Count == 0 && _mode != InteractionMode.DrawPenHandle) return;
        _penAnchors.Clear();
        if (_mode == InteractionMode.DrawPenHandle)
            _mode = InteractionMode.None;
        InvalidateVisual();
    }

    private static DesignNode CreateNodeForTool(DesignTool tool, double x, double y, double w, double h) => tool switch
    {
        DesignTool.Frame => new DesignNode { Name = "Frame", Kind = DesignNodeKind.Frame, X = x, Y = y, Width = w, Height = h, FillHex = "#131924", StrokeHex = "#334155", StrokeWidth = 1.5, CornerRadius = 12 },
        DesignTool.Ellipse => new DesignNode { Name = "Ellipse", Kind = DesignNodeKind.Ellipse, X = x, Y = y, Width = w, Height = h, FillHex = "#312E81", StrokeHex = "#A78BFA", StrokeWidth = 1.75, Text = "Node", HasShadow = true },
        DesignTool.Diamond => new DesignNode { Name = "Decision", Kind = DesignNodeKind.Diamond, X = x, Y = y, Width = w, Height = h, FillHex = "#422006", StrokeHex = "#FBBF24", StrokeWidth = 1.75, Text = "Decision?", HasShadow = true },
        DesignTool.Text => new DesignNode { Name = "Text", Kind = DesignNodeKind.Text, X = x, Y = y, Width = Math.Max(140, w), Height = Math.Max(36, h), FillHex = "transparent", StrokeWidth = 0, Text = "Double-click to edit", FontSize = 18, Bold = true, TextAlign = "Left" },
        DesignTool.Sticky => new DesignNode { Name = "Sticky Note", Kind = DesignNodeKind.StickyNote, X = x, Y = y, Width = w, Height = h, FillHex = "#FEF08A", StrokeHex = "#EAB308", StrokeWidth = 1, CornerRadius = 4, Text = "Sticky note...", TextColorHex = "#1E293B", FontSize = 13, TextAlign = "Left", HasShadow = true },
        _ => new DesignNode { Name = "Rectangle", Kind = DesignNodeKind.Rectangle, X = x, Y = y, Width = w, Height = h, FillHex = "#1E293B", StrokeHex = "#4F8CFF", StrokeWidth = 1.75, CornerRadius = 10, Text = "Component", HasShadow = true }
    };

    private void SetToolAndNotify(DesignTool tool)
    {
        ActiveTool = tool;
        ToolChanged?.Invoke(tool);
    }

    private void CaptureInitialBounds(IEnumerable<DesignNode> nodes)
    {
        _initialBounds = nodes.ToDictionary(n => n.Id, n => (
            n.X, n.Y, n.Width, n.Height, n.Rotation,
            n.Kind == DesignNodeKind.Path ? n.Points.ToList() : null,
            n.Kind == DesignNodeKind.Path ? n.BezierAnchors.ToList() : null), StringComparer.Ordinal);
    }

    private DesignNode? FindNode(string id) => Page?.Nodes.FirstOrDefault(n => string.Equals(n.Id, id, StringComparison.Ordinal));

    private (string NodeId, AnchorSide Side)? HitTestAnchorPort(Point world)
    {
        if (Page is null) return null;
        var tol = 9.0 / Zoom;
        foreach (var n in Page.Nodes.Where(x => x.IsVisible && !x.IsConnector && !x.IsFrame).Reverse())
        {
            foreach (var side in new[] { AnchorSide.Top, AnchorSide.Right, AnchorSide.Bottom, AnchorSide.Left })
            {
                var pt = ToAvPoint(DesignLayoutEngine.GetAnchorPoint(n, side));
                if (Distance(world, pt) <= tol)
                    return (n.Id, side);
            }
        }
        return null;
    }

    private DesignNode? HitTestNode(Point world)
    {
        if (Page is null) return null;
        // 1. Non-frame, non-connector shapes top-to-bottom
        foreach (var n in Page.Nodes.Where(x => x.IsVisible && !x.IsFrame && !x.IsConnector).Reverse())
        {
            if (new Rect(n.X, n.Y, Math.Max(8, n.Width), Math.Max(8, n.Height)).Contains(world))
                return n;
        }
        // 2. Connectors
        var connTol = 8.0 / Zoom;
        foreach (var c in Page.Nodes.Where(x => x.IsVisible && x.IsConnector).Reverse())
        {
            var route = DesignLayoutEngine.ComputeConnectorRoute(Page, c);
            for (var i = 1; i < route.Points.Count; i++)
            {
                if (DistanceToSegment(world, ToAvPoint(route.Points[i - 1]), ToAvPoint(route.Points[i])) <= connTol)
                    return c;
            }
        }
        // 3. Frames (either header bar or frame border/interior)
        foreach (var f in Page.Nodes.Where(x => x.IsVisible && x.IsFrame).Reverse())
        {
            var headerRect = new Rect(f.X, f.Y - 24, Math.Min(f.Width, 260), 24);
            if (headerRect.Contains(world) || new Rect(f.X, f.Y, f.Width, f.Height).Contains(world))
                return f;
        }
        return null;
    }

    private Bitmap? GetOrDecodeImage(string id, string base64)
    {
        if (_imageCache.TryGetValue(id, out var existing)) return existing;
        try
        {
            var bytes = Convert.FromBase64String(base64);
            using var ms = new MemoryStream(bytes);
            var bmp = new Bitmap(ms);
            _imageCache[id] = bmp;
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static (string Name, Point Pt)[] GetResizeHandles(Rect r) =>
    [
        ("NW", r.TopLeft), ("N", new Point(r.Center.X, r.Top)), ("NE", r.TopRight),
        ("E", new Point(r.Right, r.Center.Y)), ("SE", r.BottomRight),
        ("S", new Point(r.Center.X, r.Bottom)), ("SW", r.BottomLeft), ("W", new Point(r.Left, r.Center.Y))
    ];

    private static Rect MakeRect(Point a, Point b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
    private static Point ToAvPoint(DesignPoint p) => new(p.X, p.Y);
    private static double Distance(Point a, Point b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static double DistanceToSegment(Point p, Point a, Point b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-6) return Distance(p, a);
        var t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq, 0, 1);
        return Distance(p, new Point(a.X + t * dx, a.Y + t * dy));
    }

    private static Color ParseColor(string? hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        return Color.TryParse(hex, out var c) ? c : fallback;
    }
}
