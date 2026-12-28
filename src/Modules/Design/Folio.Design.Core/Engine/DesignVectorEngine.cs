using Folio.Design.Core.Models;
using SkiaSharp;

namespace Folio.Design.Core.Engine;

/// <summary>
/// Vector geometry engine: converts DesignNodes to Skia paths, executes Figma-style
/// Boolean Operations (Union / Subtract / Intersect / Exclude), and extracts normalized
/// cubic Bézier anchors for live vector editing, SVG, and Skia rendering.
/// </summary>
public static class DesignVectorEngine
{
    public static SKPath BuildWorldPath(DesignNode n)
    {
        var rect = new SKRect((float)n.X, (float)n.Y, (float)(n.X + Math.Max(1, n.Width)), (float)(n.Y + Math.Max(1, n.Height)));
        using var pb = new SKPathBuilder();

        switch (n.Kind)
        {
            case DesignNodeKind.Ellipse:
                pb.AddOval(rect);
                break;
            case DesignNodeKind.Diamond:
                pb.MoveTo(rect.MidX, rect.Top);
                pb.LineTo(rect.Right, rect.MidY);
                pb.LineTo(rect.MidX, rect.Bottom);
                pb.LineTo(rect.Left, rect.MidY);
                pb.Close();
                break;
            case DesignNodeKind.Parallelogram:
            {
                var skew = Math.Min(22f, rect.Width * 0.16f);
                pb.MoveTo(rect.Left + skew, rect.Top);
                pb.LineTo(rect.Right, rect.Top);
                pb.LineTo(rect.Right - skew, rect.Bottom);
                pb.LineTo(rect.Left, rect.Bottom);
                pb.Close();
                break;
            }
            case DesignNodeKind.Document:
            {
                var waveH = Math.Min(14f, rect.Height * 0.16f);
                pb.MoveTo(rect.Left, rect.Top);
                pb.LineTo(rect.Right, rect.Top);
                pb.LineTo(rect.Right, rect.Bottom - waveH);
                pb.QuadTo(rect.Left + rect.Width * 0.75f, rect.Bottom - waveH * 2.2f, rect.MidX, rect.Bottom - waveH);
                pb.QuadTo(rect.Left + rect.Width * 0.25f, rect.Bottom + waveH * 0.3f, rect.Left, rect.Bottom - waveH);
                pb.Close();
                break;
            }
            case DesignNodeKind.Cloud:
            {
                var x = rect.Left; var y = rect.Top; var w = rect.Width; var h = rect.Height;
                pb.MoveTo(x + w * 0.22f, y + h * 0.88f);
                pb.CubicTo(x + w * 0.04f, y + h * 0.88f, x + w * 0.02f, y + h * 0.44f, x + w * 0.20f, y + h * 0.42f);
                pb.CubicTo(x + w * 0.22f, y + h * 0.10f, x + w * 0.62f, y + h * 0.06f, x + w * 0.70f, y + h * 0.34f);
                pb.CubicTo(x + w * 0.96f, y + h * 0.32f, x + w * 0.98f, y + h * 0.88f, x + w * 0.78f, y + h * 0.88f);
                pb.Close();
                break;
            }
            case DesignNodeKind.Path when n.BezierAnchors.Count >= 2:
                AppendBezierAnchorsToBuilder(pb, n.X, n.Y, n.BezierAnchors, n.IsClosedPath);
                break;
            case DesignNodeKind.Path when n.Points.Count >= 2:
                pb.MoveTo((float)(n.X + n.Points[0].X), (float)(n.Y + n.Points[0].Y));
                for (var i = 1; i < n.Points.Count; i++)
                    pb.LineTo((float)(n.X + n.Points[i].X), (float)(n.Y + n.Points[i].Y));
                if (n.IsClosedPath) pb.Close();
                break;
            default:
            {
                var rad = n.Kind == DesignNodeKind.Pill ? rect.Height / 2f : (float)Math.Clamp(n.CornerRadius, 0, Math.Min(rect.Width, rect.Height) / 2f);
                if (rad > 0.5f)
                    pb.AddRoundRect(rect, rad, rad);
                else
                    pb.AddRect(rect);
                break;
            }
        }

        var path = pb.Detach();
        if (n.Kind == DesignNodeKind.Path && n.BezierAnchors.Any(a => a.IsSubPathStart))
            path.FillType = SKPathFillType.EvenOdd;
        if (Math.Abs(n.Rotation) > 0.01)
        {
            var mat = SKMatrix.CreateRotationDegrees((float)n.Rotation, rect.MidX, rect.MidY);
            path.Transform(mat);
        }
        return path;
    }

    public static void AppendBezierAnchorsToBuilder(SKPathBuilder pb, double originX, double originY, IReadOnlyList<BezierAnchor> anchors, bool closed)
    {
        if (anchors.Count < 2) return;

        var contourStart = 0;
        for (var i = 0; i <= anchors.Count; i++)
        {
            var isBreak = i == anchors.Count || (i > contourStart && anchors[i].IsSubPathStart);
            if (!isBreak) continue;

            var count = i - contourStart;
            if (count >= 2)
            {
                var first = anchors[contourStart];
                pb.MoveTo((float)(originX + first.X), (float)(originY + first.Y));
                for (var j = contourStart + 1; j < i; j++)
                {
                    var prev = anchors[j - 1];
                    var cur = anchors[j];
                    if (IsStraightSegment(prev, cur))
                    {
                        pb.LineTo((float)(originX + cur.X), (float)(originY + cur.Y));
                    }
                    else
                    {
                        pb.CubicTo(
                            (float)(originX + prev.X + prev.OutDx), (float)(originY + prev.Y + prev.OutDy),
                            (float)(originX + cur.X + cur.InDx), (float)(originY + cur.Y + cur.InDy),
                            (float)(originX + cur.X), (float)(originY + cur.Y));
                    }
                }
                if (closed)
                {
                    var last = anchors[i - 1];
                    if (!IsStraightSegment(last, first))
                    {
                        pb.CubicTo(
                            (float)(originX + last.X + last.OutDx), (float)(originY + last.Y + last.OutDy),
                            (float)(originX + first.X + first.InDx), (float)(originY + first.Y + first.InDy),
                            (float)(originX + first.X), (float)(originY + first.Y));
                    }
                    pb.Close();
                }
            }
            contourStart = i;
        }
    }

    public static void FlipNodeGeometry(DesignNode n, bool horizontal)
    {
        if (n.Kind != DesignNodeKind.Path) return;
        if (n.BezierAnchors.Count > 0)
        {
            n.BezierAnchors = horizontal
                ? n.BezierAnchors.Select(a => a with { X = n.Width - a.X, InDx = -a.InDx, OutDx = -a.OutDx }).ToList()
                : n.BezierAnchors.Select(a => a with { Y = n.Height - a.Y, InDy = -a.InDy, OutDy = -a.OutDy }).ToList();
            n.Points = n.BezierAnchors.Select(a => new DesignPoint(a.X, a.Y)).ToList();
        }
        else if (n.Points.Count > 0)
        {
            n.Points = horizontal
                ? n.Points.Select(pt => new DesignPoint(n.Width - pt.X, pt.Y)).ToList()
                : n.Points.Select(pt => new DesignPoint(pt.X, n.Height - pt.Y)).ToList();
        }
    }

    public static bool IsStraightSegment(BezierAnchor a, BezierAnchor b)
        => Math.Abs(a.OutDx) < 0.05 && Math.Abs(a.OutDy) < 0.05 && Math.Abs(b.InDx) < 0.05 && Math.Abs(b.InDy) < 0.05;

    /// <summary>
    /// Executes a SkiaSharp Boolean Operation across 2 or more shapes and produces a normalized editable vector Path node.
    /// </summary>
    public static DesignNode? PerformBooleanOp(IReadOnlyList<DesignNode> sources, VectorBooleanOp op)
    {
        if (sources.Count < 2) return null;

        var skOp = op switch
        {
            VectorBooleanOp.Union => SKPathOp.Union,
            VectorBooleanOp.Subtract => SKPathOp.Difference,
            VectorBooleanOp.Intersect => SKPathOp.Intersect,
            VectorBooleanOp.Exclude => SKPathOp.Xor,
            _ => SKPathOp.Union
        };

        var acc = BuildWorldPath(sources[0]);
        for (var i = 1; i < sources.Count; i++)
        {
            using var next = BuildWorldPath(sources[i]);
            var combined = acc.Op(next, skOp);
            acc.Dispose();
            if (combined is null) return null;
            acc = combined;
        }

        using (acc)
        {
            var bounds = acc.TightBounds;
            if (bounds.IsEmpty || bounds.Width < 1 || bounds.Height < 1)
                return null;

            var anchors = ExtractBezierAnchors(acc, bounds.Left, bounds.Top);
            if (anchors.Count < 2) return null;

            var first = sources[0];
            return new DesignNode
            {
                Name = $"{op} Path",
                Kind = DesignNodeKind.Path,
                ParentId = first.ParentId,
                X = Math.Round(bounds.Left, 2),
                Y = Math.Round(bounds.Top, 2),
                Width = Math.Max(4, Math.Round(bounds.Width, 2)),
                Height = Math.Max(4, Math.Round(bounds.Height, 2)),
                FillHex = first.FillHex,
                GradientEndHex = first.GradientEndHex,
                GradientAngle = first.GradientAngle,
                GradientKind = first.GradientKind,
                StrokeHex = first.StrokeHex,
                StrokeWidth = first.StrokeWidth,
                StrokeDash = first.StrokeDash,
                Opacity = first.Opacity,
                HasShadow = first.HasShadow,
                ShadowColorHex = first.ShadowColorHex,
                ShadowBlur = first.ShadowBlur,
                ShadowOffsetX = first.ShadowOffsetX,
                ShadowOffsetY = first.ShadowOffsetY,
                IsClosedPath = true,
                BezierAnchors = anchors,
                Points = anchors.Select(a => new DesignPoint(a.X, a.Y)).ToList()
            };
        }
    }

    private static List<BezierAnchor> ExtractBezierAnchors(SKPath path, float originX, float originY)
    {
        var contours = new List<List<BezierAnchor>>();
        List<BezierAnchor>? current = null;
        using var iter = path.CreateRawIterator();
        var pts = new SKPoint[4];
        SKPathVerb verb;

        void FinalizeCurrentContour()
        {
            if (current is null || current.Count < 2)
                return;

            // Merge closing duplicate anchor back into contour[0]
            if (current.Count > 2)
            {
                var first = current[0];
                var last = current[^1];
                if (Math.Abs(first.X - last.X) < 0.5 && Math.Abs(first.Y - last.Y) < 0.5)
                {
                    current[0] = first with { InDx = last.InDx, InDy = last.InDy };
                    current.RemoveAt(current.Count - 1);
                }
            }
            if (current.Count >= 2)
                contours.Add(current);
        }

        while ((verb = iter.Next(pts)) != SKPathVerb.Done)
        {
            switch (verb)
            {
                case SKPathVerb.Move:
                    FinalizeCurrentContour();
                    current = [new BezierAnchor(pts[0].X - originX, pts[0].Y - originY)];
                    break;
                case SKPathVerb.Line:
                    current ??= [new BezierAnchor(pts[0].X - originX, pts[0].Y - originY)];
                    current.Add(new BezierAnchor(pts[1].X - originX, pts[1].Y - originY));
                    break;
                case SKPathVerb.Quad:
                {
                    current ??= [new BezierAnchor(pts[0].X - originX, pts[0].Y - originY)];
                    var p0 = pts[0];
                    var p1 = pts[1];
                    var p2 = pts[2];
                    var c1x = p0.X + 2.0 / 3.0 * (p1.X - p0.X);
                    var c1y = p0.Y + 2.0 / 3.0 * (p1.Y - p0.Y);
                    var c2x = p2.X + 2.0 / 3.0 * (p1.X - p2.X);
                    var c2y = p2.Y + 2.0 / 3.0 * (p1.Y - p2.Y);
                    AppendCubic(current, originX, originY, c1x, c1y, c2x, c2y, p2.X, p2.Y);
                    break;
                }
                case SKPathVerb.Conic:
                {
                    current ??= [new BezierAnchor(pts[0].X - originX, pts[0].Y - originY)];
                    var quads = SKPath.ConvertConicToQuads(pts[0], pts[1], pts[2], iter.ConicWeight(), 1);
                    for (var q = 0; q + 2 < quads.Length; q += 2)
                    {
                        var p0 = quads[q];
                        var p1 = quads[q + 1];
                        var p2 = quads[q + 2];
                        var c1x = p0.X + 2.0 / 3.0 * (p1.X - p0.X);
                        var c1y = p0.Y + 2.0 / 3.0 * (p1.Y - p0.Y);
                        var c2x = p2.X + 2.0 / 3.0 * (p1.X - p2.X);
                        var c2y = p2.Y + 2.0 / 3.0 * (p1.Y - p2.Y);
                        AppendCubic(current, originX, originY, c1x, c1y, c2x, c2y, p2.X, p2.Y);
                    }
                    break;
                }
                case SKPathVerb.Cubic:
                    current ??= [new BezierAnchor(pts[0].X - originX, pts[0].Y - originY)];
                    AppendCubic(current, originX, originY, pts[1].X, pts[1].Y, pts[2].X, pts[2].Y, pts[3].X, pts[3].Y);
                    break;
                case SKPathVerb.Close:
                    FinalizeCurrentContour();
                    current = null;
                    break;
            }
        }

        FinalizeCurrentContour();

        var result = new List<BezierAnchor>();
        for (var cIdx = 0; cIdx < contours.Count; cIdx++)
        {
            var c = contours[cIdx];
            if (cIdx > 0)
                c[0] = c[0] with { IsSubPathStart = true };
            result.AddRange(c);
        }
        return result;
    }

    private static void AppendCubic(
        List<BezierAnchor> list,
        float originX,
        float originY,
        double c1x,
        double c1y,
        double c2x,
        double c2y,
        double endX,
        double endY)
    {
        if (list.Count > 0)
        {
            var prev = list[^1];
            list[^1] = prev with
            {
                OutDx = (c1x - originX) - prev.X,
                OutDy = (c1y - originY) - prev.Y
            };
        }

        var ex = endX - originX;
        var ey = endY - originY;
        list.Add(new BezierAnchor(ex, ey, (c2x - originX) - ex, (c2y - originY) - ey, 0, 0));
    }
}
