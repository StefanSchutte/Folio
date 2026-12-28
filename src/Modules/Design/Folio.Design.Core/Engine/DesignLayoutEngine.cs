using Folio.Design.Core.Models;

namespace Folio.Design.Core.Engine;

public sealed record SnapGuide(bool IsVertical, double Position, double Start, double End, string? DistanceLabel = null);

public sealed record ConnectorRouteResult(
    IReadOnlyList<DesignPoint> Points,
    DesignPoint LabelPosition,
    double StartAngleRadians,
    double EndAngleRadians);

public sealed record DistanceRedline(double X1, double Y1, double X2, double Y2, double DistancePx);

public static class DesignLayoutEngine
{
    public static DesignPoint GetAnchorPoint(DesignNode node, AnchorSide side)
    {
        var cx = node.X + node.Width / 2.0;
        var cy = node.Y + node.Height / 2.0;
        var pt = side switch
        {
            AnchorSide.Top => new DesignPoint(cx, node.Y),
            AnchorSide.Right => new DesignPoint(node.X + node.Width, cy),
            AnchorSide.Bottom => new DesignPoint(cx, node.Y + node.Height),
            AnchorSide.Left => new DesignPoint(node.X, cy),
            _ => new DesignPoint(cx, cy)
        };

        if (Math.Abs(node.Rotation) > 0.01)
        {
            var rad = node.Rotation * Math.PI / 180.0;
            var cos = Math.Cos(rad);
            var sin = Math.Sin(rad);
            var dx = pt.X - cx;
            var dy = pt.Y - cy;
            return new DesignPoint(cx + dx * cos - dy * sin, cy + dx * sin + dy * cos);
        }

        return pt;
    }

    public static (AnchorSide Source, AnchorSide Target) ResolveAnchorSides(
        DesignNode? source,
        AnchorSide requestedSource,
        DesignNode? target,
        AnchorSide requestedTarget,
        DesignPoint fallbackStart,
        DesignPoint fallbackEnd)
    {
        var sx = source is not null ? source.X + source.Width / 2.0 : fallbackStart.X;
        var sy = source is not null ? source.Y + source.Height / 2.0 : fallbackStart.Y;
        var tx = target is not null ? target.X + target.Width / 2.0 : fallbackEnd.X;
        var ty = target is not null ? target.Y + target.Height / 2.0 : fallbackEnd.Y;

        var dx = tx - sx;
        var dy = ty - sy;

        AnchorSide autoSrc, autoDst;
        if (Math.Abs(dx) >= Math.Abs(dy))
        {
            autoSrc = dx >= 0 ? AnchorSide.Right : AnchorSide.Left;
            autoDst = dx >= 0 ? AnchorSide.Left : AnchorSide.Right;
        }
        else
        {
            autoSrc = dy >= 0 ? AnchorSide.Bottom : AnchorSide.Top;
            autoDst = dy >= 0 ? AnchorSide.Top : AnchorSide.Bottom;
        }

        return (
            requestedSource == AnchorSide.Auto ? autoSrc : requestedSource,
            requestedTarget == AnchorSide.Auto ? autoDst : requestedTarget);
    }

    public static ConnectorRouteResult ComputeConnectorRoute(DesignPage page, DesignNode connector)
    {
        var source = !string.IsNullOrEmpty(connector.SourceNodeId)
            ? page.Nodes.FirstOrDefault(n => string.Equals(n.Id, connector.SourceNodeId, StringComparison.Ordinal))
            : null;
        var target = !string.IsNullOrEmpty(connector.TargetNodeId)
            ? page.Nodes.FirstOrDefault(n => string.Equals(n.Id, connector.TargetNodeId, StringComparison.Ordinal))
            : null;

        var fallbackStart = new DesignPoint(connector.X, connector.Y);
        var fallbackEnd = new DesignPoint(connector.EndX, connector.EndY);

        var (srcSide, dstSide) = ResolveAnchorSides(
            source, connector.SourceSide, target, connector.TargetSide, fallbackStart, fallbackEnd);

        var p0 = source is not null ? GetAnchorPoint(source, srcSide) : fallbackStart;
        var p1 = target is not null ? GetAnchorPoint(target, dstSide) : fallbackEnd;

        var pts = new List<DesignPoint>();
        if (connector.Routing == ConnectorRouting.Straight)
        {
            pts.Add(p0);
            pts.Add(p1);
        }
        else if (connector.Routing == ConnectorRouting.Curved)
        {
            // Sample smooth cubic Bezier into 20 crisp segments
            var dist = Math.Max(40, Math.Min(160, Hypot(p1.X - p0.X, p1.Y - p0.Y) * 0.45));
            var c1 = OffsetBySide(p0, srcSide, dist);
            var c2 = OffsetBySide(p1, dstSide, dist);
            const int steps = 20;
            for (var i = 0; i <= steps; i++)
            {
                var t = i / (double)steps;
                var u = 1.0 - t;
                var x = u * u * u * p0.X + 3 * u * u * t * c1.X + 3 * u * t * t * c2.X + t * t * t * p1.X;
                var y = u * u * u * p0.Y + 3 * u * u * t * c1.Y + 3 * u * t * t * c2.Y + t * t * t * p1.Y;
                pts.Add(new DesignPoint(x, y));
            }
        }
        else
        {
            // Orthogonal Manhattan elbow routing with clean exit/entry stubs
            const double stub = 24;
            var sOut = OffsetBySide(p0, srcSide, stub);
            var tOut = OffsetBySide(p1, dstSide, stub);
            pts.Add(p0);
            pts.Add(sOut);

            var horizontalStart = srcSide is AnchorSide.Left or AnchorSide.Right;
            var horizontalEnd = dstSide is AnchorSide.Left or AnchorSide.Right;

            if (horizontalStart && horizontalEnd)
            {
                var midX = (sOut.X + tOut.X) / 2.0;
                pts.Add(new DesignPoint(midX, sOut.Y));
                pts.Add(new DesignPoint(midX, tOut.Y));
            }
            else if (!horizontalStart && !horizontalEnd)
            {
                var midY = (sOut.Y + tOut.Y) / 2.0;
                pts.Add(new DesignPoint(sOut.X, midY));
                pts.Add(new DesignPoint(tOut.X, midY));
            }
            else if (horizontalStart)
            {
                pts.Add(new DesignPoint(tOut.X, sOut.Y));
            }
            else
            {
                pts.Add(new DesignPoint(sOut.X, tOut.Y));
            }

            pts.Add(tOut);
            pts.Add(p1);
        }

        // Compute midpoint along polyline length for connector label
        var labelPos = ComputePolylineMidpoint(pts);
        var startAngle = pts.Count >= 2 ? Math.Atan2(pts[0].Y - pts[1].Y, pts[0].X - pts[1].X) : 0;
        var endAngle = pts.Count >= 2 ? Math.Atan2(pts[^1].Y - pts[^2].Y, pts[^1].X - pts[^2].X) : 0;
        return new ConnectorRouteResult(pts, labelPos, startAngle, endAngle);
    }

    private static DesignPoint OffsetBySide(DesignPoint p, AnchorSide side, double dist) => side switch
    {
        AnchorSide.Top => new DesignPoint(p.X, p.Y - dist),
        AnchorSide.Right => new DesignPoint(p.X + dist, p.Y),
        AnchorSide.Bottom => new DesignPoint(p.X, p.Y + dist),
        AnchorSide.Left => new DesignPoint(p.X - dist, p.Y),
        _ => p
    };

    private static double Hypot(double dx, double dy) => Math.Sqrt(dx * dx + dy * dy);

    private static DesignPoint ComputePolylineMidpoint(List<DesignPoint> pts)
    {
        if (pts.Count == 0) return new DesignPoint(0, 0);
        if (pts.Count == 1) return pts[0];

        double total = 0;
        for (var i = 1; i < pts.Count; i++)
            total += Hypot(pts[i].X - pts[i - 1].X, pts[i].Y - pts[i - 1].Y);

        var half = total / 2.0;
        double acc = 0;
        for (var i = 1; i < pts.Count; i++)
        {
            var seg = Hypot(pts[i].X - pts[i - 1].X, pts[i].Y - pts[i - 1].Y);
            if (acc + seg >= half && seg > 1e-6)
            {
                var ratio = (half - acc) / seg;
                return new DesignPoint(
                    pts[i - 1].X + (pts[i].X - pts[i - 1].X) * ratio,
                    pts[i - 1].Y + (pts[i].Y - pts[i - 1].Y) * ratio);
            }
            acc += seg;
        }
        return pts[pts.Count / 2];
    }

    /// <summary>
    /// Applies Figma-style Horizontal/Vertical Flex Auto-Layout to all child nodes of a Frame.
    /// </summary>
    public static int ApplyAutoLayout(DesignPage page, DesignNode frame)
    {
        if (!frame.IsFrame || frame.AutoLayout == AutoLayoutDirection.None)
            return 0;

        var children = page.Nodes
            .Where(n => !ReferenceEquals(n, frame) && !n.IsConnector && n.IsVisible &&
                        (string.Equals(n.ParentId, frame.Id, StringComparison.Ordinal) ||
                         IsContainedIn(n, frame)))
            .ToList();

        if (children.Count == 0)
            return 0;

        foreach (var child in children)
            child.ParentId = frame.Id;

        var pad = Math.Max(0, frame.LayoutPadding);
        var gap = Math.Max(0, frame.LayoutGap);

        if (frame.AutoLayout == AutoLayoutDirection.Horizontal)
        {
            var cursorX = frame.X + pad;
            var maxH = children.Max(c => c.Height);
            var innerH = Math.Max(frame.Height - pad * 2, maxH);
            foreach (var child in children)
            {
                child.X = cursorX;
                child.Y = frame.LayoutAlign switch
                {
                    "Center" => frame.Y + pad + (innerH - child.Height) / 2.0,
                    "End" => frame.Y + pad + (innerH - child.Height),
                    _ => frame.Y + pad
                };
                cursorX += child.Width + gap;
            }

            var requiredW = (cursorX - gap) - frame.X + pad;
            frame.Width = Math.Max(frame.Width, requiredW);
            frame.Height = Math.Max(frame.Height, maxH + pad * 2);
        }
        else
        {
            var cursorY = frame.Y + pad;
            var maxW = children.Max(c => c.Width);
            var innerW = Math.Max(frame.Width - pad * 2, maxW);
            foreach (var child in children)
            {
                child.Y = cursorY;
                child.X = frame.LayoutAlign switch
                {
                    "Center" => frame.X + pad + (innerW - child.Width) / 2.0,
                    "End" => frame.X + pad + (innerW - child.Width),
                    _ => frame.X + pad
                };
                cursorY += child.Height + gap;
            }

            var requiredH = (cursorY - gap) - frame.Y + pad;
            frame.Width = Math.Max(frame.Width, maxW + pad * 2);
            frame.Height = Math.Max(frame.Height, requiredH);
        }

        return children.Count;
    }

    private static bool IsContainedIn(DesignNode child, DesignNode frame)
    {
        var cx = child.X + child.Width / 2.0;
        var cy = child.Y + child.Height / 2.0;
        return cx >= frame.X && cx <= frame.X + frame.Width &&
               cy >= frame.Y && cy <= frame.Y + frame.Height;
    }

    /// <summary>
    /// Algorithmic hierarchical auto-layout (draw.io style) using topological layering.
    /// Supports both free top-level nodes and subgraph Frames containing child nodes.
    /// </summary>
    public static int AutoArrangeDiagram(DesignPage page, bool leftToRight, double originX = 80, double originY = 80)
    {
        var visibleConnectors = page.Nodes.Where(n => n.IsConnector && n.IsVisible).ToList();
        var visibleFrames = page.Nodes.Where(n => n.IsFrame && n.IsVisible).ToList();

        // 1. Arrange children inside each subgraph frame first and fit each frame cleanly around its children
        var frameChildren = new Dictionary<string, List<DesignNode>>(StringComparer.Ordinal);
        var arrangedCount = 0;

        foreach (var frame in visibleFrames)
        {
            var children = page.Nodes
                .Where(n => !n.IsConnector && !n.IsFrame && n.IsVisible && string.Equals(n.ParentId, frame.Id, StringComparison.Ordinal))
                .ToList();
            if (children.Count == 0) continue;

            frameChildren[frame.Id] = children;
            var childMap = children.ToDictionary(c => c.Id, c => c.Id, StringComparer.Ordinal);
            ArrangeLayerGraph(children, visibleConnectors, childMap, leftToRight, 0, 0, gapMain: 68, gapCross: 36, centerTargetCross: 0);
            arrangedCount += children.Count;

            const double padX = 28;
            const double padTop = 36;
            const double padBottom = 28;
            var minX = children.Min(c => c.X);
            var minY = children.Min(c => c.Y);
            var maxX = children.Max(c => c.X + c.Width);
            var maxY = children.Max(c => c.Y + c.Height);

            frame.Width = Math.Max(180, Math.Round((maxX - minX) + padX * 2));
            frame.Height = Math.Max(120, Math.Round((maxY - minY) + padTop + padBottom));

            // Position children cleanly inside frame's current origin before top-level placement
            var shiftX = frame.X + padX - minX;
            var shiftY = frame.Y + padTop - minY;
            foreach (var c in children)
            {
                c.X = Math.Round(c.X + shiftX);
                c.Y = Math.Round(c.Y + shiftY);
            }
        }

        // 2. Arrange top-level items: free shapes + subgraph frames that contain children
        var freeShapes = page.Nodes
            .Where(n => !n.IsConnector && !n.IsFrame && n.IsVisible && string.IsNullOrEmpty(n.ParentId))
            .ToList();
        var topLevelItems = new List<DesignNode>(freeShapes.Count + frameChildren.Count);
        topLevelItems.AddRange(freeShapes);
        foreach (var frame in visibleFrames)
        {
            if (frameChildren.ContainsKey(frame.Id))
                topLevelItems.Add(frame);
        }

        if (topLevelItems.Count == 0)
            return arrangedCount;

        // Map every node ID (including child nodes inside subgraphs) to its top-level representative
        var nodeToTopId = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in topLevelItems)
            nodeToTopId[item.Id] = item.Id;
        foreach (var (frameId, children) in frameChildren)
        {
            foreach (var c in children)
                nodeToTopId[c.Id] = frameId;
        }

        // Record previous frame positions so moving a frame moves all its children together
        var prevFramePos = frameChildren.Keys.ToDictionary(
            id => id,
            id =>
            {
                var f = visibleFrames.First(x => string.Equals(x.Id, id, StringComparison.Ordinal));
                return (f.X, f.Y);
            },
            StringComparer.Ordinal);

        ArrangeLayerGraph(
            topLevelItems,
            visibleConnectors,
            nodeToTopId,
            leftToRight,
            originX,
            originY,
            gapMain: 90,
            gapCross: 52,
            centerTargetCross: leftToRight ? 420 : 760);

        foreach (var (frameId, children) in frameChildren)
        {
            var f = visibleFrames.First(x => string.Equals(x.Id, frameId, StringComparison.Ordinal));
            var (oldX, oldY) = prevFramePos[frameId];
            var dx = f.X - oldX;
            var dy = f.Y - oldY;
            if (Math.Abs(dx) > 0.01 || Math.Abs(dy) > 0.01)
            {
                foreach (var c in children)
                {
                    c.X = Math.Round(c.X + dx);
                    c.Y = Math.Round(c.Y + dy);
                }
            }
        }

        return arrangedCount + freeShapes.Count;
    }

    private static void ArrangeLayerGraph(
        List<DesignNode> items,
        List<DesignNode> connectors,
        Dictionary<string, string> nodeToItemId,
        bool leftToRight,
        double originX,
        double originY,
        double gapMain,
        double gapCross,
        double centerTargetCross)
    {
        if (items.Count == 0) return;

        var itemById = items.ToDictionary(s => s.Id, StringComparer.Ordinal);
        var outgoing = items.ToDictionary(s => s.Id, _ => new List<string>(), StringComparer.Ordinal);
        var inDegree = items.ToDictionary(s => s.Id, _ => 0, StringComparer.Ordinal);
        var seenEdges = new HashSet<(string, string)>();

        foreach (var conn in connectors)
        {
            if (conn.SourceNodeId is { } rawS && conn.TargetNodeId is { } rawT &&
                nodeToItemId.TryGetValue(rawS, out var s) &&
                nodeToItemId.TryGetValue(rawT, out var t) &&
                itemById.ContainsKey(s) && itemById.ContainsKey(t) &&
                !string.Equals(s, t, StringComparison.Ordinal) &&
                seenEdges.Add((s, t)))
            {
                outgoing[s].Add(t);
                inDegree[t]++;
            }
        }

        // Kahn topological layering
        var layerOf = new Dictionary<string, int>(StringComparer.Ordinal);
        var queue = new Queue<string>(inDegree.Where(kv => kv.Value == 0).Select(kv => kv.Key));
        foreach (var root in queue)
            layerOf[root] = 0;

        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            var curLayer = layerOf[cur];
            foreach (var next in outgoing[cur])
            {
                layerOf[next] = Math.Max(layerOf.GetValueOrDefault(next, 0), curLayer + 1);
                inDegree[next]--;
                if (inDegree[next] == 0)
                    queue.Enqueue(next);
            }
        }

        var fallbackLayer = layerOf.Count > 0 ? layerOf.Values.Max() + 1 : 0;
        foreach (var s in items)
        {
            if (!layerOf.ContainsKey(s.Id))
                layerOf[s.Id] = fallbackLayer;
        }

        var groups = items.GroupBy(s => layerOf[s.Id]).OrderBy(g => g.Key).ToList();

        if (leftToRight)
        {
            var curX = originX;
            foreach (var g in groups)
            {
                var list = g.ToList();
                var colW = list.Max(n => n.Width);
                var totalH = list.Sum(n => n.Height) + gapCross * (list.Count - 1);
                var curY = originY + Math.Max(0, (centerTargetCross - totalH) / 2.0);
                foreach (var n in list)
                {
                    n.X = Math.Round(curX + (colW - n.Width) / 2.0);
                    n.Y = Math.Round(curY);
                    curY += n.Height + gapCross;
                }
                curX += colW + gapMain;
            }
        }
        else
        {
            var curY = originY;
            foreach (var g in groups)
            {
                var list = g.ToList();
                var rowH = list.Max(n => n.Height);
                var totalW = list.Sum(n => n.Width) + gapCross * (list.Count - 1);
                var curX = originX + Math.Max(0, (centerTargetCross - totalW) / 2.0);
                foreach (var n in list)
                {
                    n.X = Math.Round(curX);
                    n.Y = Math.Round(curY + (rowH - n.Height) / 2.0);
                    curX += n.Width + gapCross;
                }
                curY += rowH + gapMain;
            }
        }
    }

    public static (double SnappedX, double SnappedY, List<SnapGuide> Guides) ComputeSnap(
        DesignPage page,
        DesignNode moving,
        double proposedX,
        double proposedY,
        bool snapToGrid,
        double gridSize = 16,
        double threshold = 6)
    {
        var guides = new List<SnapGuide>();
        var x = proposedX;
        var y = proposedY;

        if (snapToGrid && gridSize > 1)
        {
            x = Math.Round(x / gridSize) * gridSize;
            y = Math.Round(y / gridSize) * gridSize;
        }

        var others = page.Nodes.Where(n => !ReferenceEquals(n, moving) && !n.IsConnector && n.IsVisible).ToList();
        double? bestDx = null;
        double? bestDy = null;
        SnapGuide? xGuide = null;
        SnapGuide? yGuide = null;

        var mLeft = x;
        var mMidX = x + moving.Width / 2.0;
        var mRight = x + moving.Width;
        var mTop = y;
        var mMidY = y + moving.Height / 2.0;
        var mBottom = y + moving.Height;

        foreach (var o in others)
        {
            var oLeft = o.X;
            var oMidX = o.X + o.Width / 2.0;
            var oRight = o.X + o.Width;
            var oTop = o.Y;
            var oMidY = o.Y + o.Height / 2.0;
            var oBottom = o.Y + o.Height;

            void TryX(double delta, double lineX)
            {
                if (Math.Abs(delta) <= threshold && (bestDx is null || Math.Abs(delta) < Math.Abs(bestDx.Value)))
                {
                    bestDx = delta;
                    xGuide = new SnapGuide(true, lineX, Math.Min(mTop, oTop) - 16, Math.Max(mBottom, oBottom) + 16);
                }
            }

            void TryY(double delta, double lineY)
            {
                if (Math.Abs(delta) <= threshold && (bestDy is null || Math.Abs(delta) < Math.Abs(bestDy.Value)))
                {
                    bestDy = delta;
                    yGuide = new SnapGuide(false, lineY, Math.Min(mLeft, oLeft) - 16, Math.Max(mRight, oRight) + 16);
                }
            }

            TryX(oLeft - mLeft, oLeft);
            TryX(oMidX - mMidX, oMidX);
            TryX(oRight - mRight, oRight);
            TryX(oRight - mLeft, oRight);
            TryX(oLeft - mRight, oLeft);

            TryY(oTop - mTop, oTop);
            TryY(oMidY - mMidY, oMidY);
            TryY(oBottom - mBottom, oBottom);
            TryY(oBottom - mTop, oBottom);
            TryY(oTop - mBottom, oTop);
        }

        // Snap to Page Ruler Guides (Vertical & Horizontal)
        foreach (var vg in page.VerticalGuides)
        {
            void TryGuideX(double delta)
            {
                if (Math.Abs(delta) <= threshold && (bestDx is null || Math.Abs(delta) < Math.Abs(bestDx.Value)))
                {
                    bestDx = delta;
                    xGuide = new SnapGuide(true, vg, mTop - 80, mBottom + 80);
                }
            }
            TryGuideX(vg - mLeft);
            TryGuideX(vg - mMidX);
            TryGuideX(vg - mRight);
        }
        foreach (var hg in page.HorizontalGuides)
        {
            void TryGuideY(double delta)
            {
                if (Math.Abs(delta) <= threshold && (bestDy is null || Math.Abs(delta) < Math.Abs(bestDy.Value)))
                {
                    bestDy = delta;
                    yGuide = new SnapGuide(false, hg, mLeft - 80, mRight + 80);
                }
            }
            TryGuideY(hg - mTop);
            TryGuideY(hg - mMidY);
            TryGuideY(hg - mBottom);
        }

        if (bestDx is { } dx)
        {
            x += dx;
            if (xGuide is not null) guides.Add(xGuide);
        }
        if (bestDy is { } dy)
        {
            y += dy;
            if (yGuide is not null) guides.Add(yGuide);
        }

        return (x, y, guides);
    }

    /// <summary>
    /// Computes Figma-style Alt-hover redline spacing measurements between a selected node and a hovered target.
    /// </summary>
    public static List<DistanceRedline> ComputeAltDistanceRedlines(DesignNode selected, DesignNode target)
    {
        var lines = new List<DistanceRedline>();
        if (ReferenceEquals(selected, target)) return lines;

        var sL = selected.X; var sR = selected.X + selected.Width;
        var sT = selected.Y; var sB = selected.Y + selected.Height;
        var sCx = selected.X + selected.Width / 2.0;
        var sCy = selected.Y + selected.Height / 2.0;

        var tL = target.X; var tR = target.X + target.Width;
        var tT = target.Y; var tB = target.Y + target.Height;

        // Contained inside target (e.g. Frame padding redlines)
        if (sL >= tL && sR <= tR && sT >= tT && sB <= tB)
        {
            if (sL - tL >= 1) lines.Add(new DistanceRedline(tL, sCy, sL, sCy, Math.Round(sL - tL)));
            if (tR - sR >= 1) lines.Add(new DistanceRedline(sR, sCy, tR, sCy, Math.Round(tR - sR)));
            if (sT - tT >= 1) lines.Add(new DistanceRedline(sCx, tT, sCx, sT, Math.Round(sT - tT)));
            if (tB - sB >= 1) lines.Add(new DistanceRedline(sCx, sB, sCx, tB, Math.Round(tB - sB)));
            return lines;
        }

        // Horizontal separation
        if (sR < tL)
            lines.Add(new DistanceRedline(sR, sCy, tL, sCy, Math.Round(tL - sR)));
        else if (tR < sL)
            lines.Add(new DistanceRedline(tR, sCy, sL, sCy, Math.Round(sL - tR)));

        // Vertical separation
        if (sB < tT)
            lines.Add(new DistanceRedline(sCx, sB, sCx, tT, Math.Round(tT - sB)));
        else if (tB < sT)
            lines.Add(new DistanceRedline(sCx, tB, sCx, sT, Math.Round(sT - tB)));

        return lines;
    }
}
