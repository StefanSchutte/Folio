using System.Globalization;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using Folio.Core.Abstractions;
using Folio.Core.Services;
using Folio.Design.Core.Engine;
using Folio.Design.Core.Models;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using SkiaSharp;

namespace Folio.Design.Core.IO;

public static class DesignSerializer
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static async Task<DesignDocumentModel> LoadAsync(string path, CancellationToken ct = default)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".svg")
        {
            var svg = await File.ReadAllTextAsync(path, ct);
            return ImportSvg(svg, Path.GetFileNameWithoutExtension(path));
        }

        await using var fs = File.OpenRead(path);
        var model = await JsonSerializer.DeserializeAsync<DesignDocumentModel>(fs, JsonOptions, ct);
        if (model is null || model.Pages.Count == 0)
            return new DesignDocumentModel { Title = Path.GetFileNameWithoutExtension(path) };
        return model;
    }

    public static async Task SaveAsync(DesignDocumentModel model, string path, CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tempPath = path + ".folio.tmp";
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".svg")
        {
            var page = model.Pages.FirstOrDefault() ?? new DesignPage();
            await File.WriteAllTextAsync(tempPath, ExportSvg(page), new UTF8Encoding(false), ct);
        }
        else
        {
            var json = JsonSerializer.Serialize(model, JsonOptions);
            await File.WriteAllTextAsync(tempPath, json, new UTF8Encoding(false), ct);
        }

        File.Move(tempPath, path, overwrite: true);
    }

    public static (double MinX, double MinY, double Width, double Height) GetPageBounds(DesignPage page, double margin = 48)
    {
        var visible = page.Nodes.Where(n => n.IsVisible).ToList();
        if (visible.Count == 0)
            return (0, 0, 1200, 800);

        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var n in visible)
        {
            if (n.IsConnector)
            {
                var route = DesignLayoutEngine.ComputeConnectorRoute(page, n);
                foreach (var p in route.Points)
                {
                    minX = Math.Min(minX, p.X);
                    minY = Math.Min(minY, p.Y);
                    maxX = Math.Max(maxX, p.X);
                    maxY = Math.Max(maxY, p.Y);
                }
            }
            else
            {
                minX = Math.Min(minX, n.X);
                minY = Math.Min(minY, n.Y);
                maxX = Math.Max(maxX, n.X + Math.Max(1, n.Width));
                maxY = Math.Max(maxY, n.Y + Math.Max(1, n.Height));
            }
        }

        if (minX > maxX) return (0, 0, 1200, 800);
        return (minX - margin, minY - margin, Math.Max(200, (maxX - minX) + margin * 2), Math.Max(200, (maxY - minY) + margin * 2));
    }

    public static string ExportSvg(DesignPage page, bool transparentBackground = false)
    {
        var inv = CultureInfo.InvariantCulture;
        var (minX, minY, width, height) = GetPageBounds(page);
        var sb = new StringBuilder();
        sb.AppendLine(inv, $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"{minX:0.##} {minY:0.##} {width:0.##} {height:0.##}\" width=\"{Math.Ceiling(width)}\" height=\"{Math.Ceiling(height)}\">");
        sb.AppendLine("  <defs>");
        sb.AppendLine("    <filter id=\"folioShadow\" x=\"-20%\" y=\"-20%\" width=\"140%\" height=\"150%\"><feDropShadow dx=\"0\" dy=\"6\" stdDeviation=\"6\" flood-color=\"#000000\" flood-opacity=\"0.32\"/></filter>");

        foreach (var n in page.Nodes.Where(x => x.IsVisible && x.HasShadow && !x.IsConnector))
        {
            var std = Math.Max(0.5, n.ShadowBlur / 2.0);
            sb.AppendLine(inv, $"    <filter id=\"sh_{n.Id}\" x=\"-30%\" y=\"-30%\" width=\"160%\" height=\"160%\"><feDropShadow dx=\"{n.ShadowOffsetX:0.##}\" dy=\"{n.ShadowOffsetY:0.##}\" stdDeviation=\"{std:0.##}\" flood-color=\"{Esc(n.ShadowColorHex)}\"/></filter>");
        }
        foreach (var f in page.Nodes.Where(x => x.IsVisible && x.IsFrame && x.ClipContent))
        {
            sb.AppendLine(inv, $"    <clipPath id=\"clip_{f.Id}\"><rect x=\"{f.X:0.##}\" y=\"{f.Y:0.##}\" width=\"{f.Width:0.##}\" height=\"{f.Height:0.##}\" rx=\"{f.CornerRadius:0.##}\" ry=\"{f.CornerRadius:0.##}\" /></clipPath>");
        }

        foreach (var n in page.Nodes.Where(x => x.IsVisible && !string.IsNullOrWhiteSpace(x.GradientEndHex)))
        {
            if (n.GradientKind == DesignGradientKind.Radial)
            {
                sb.AppendLine(inv, $"    <radialGradient id=\"grad_{n.Id}\" cx=\"50%\" cy=\"50%\" r=\"50%\">");
                sb.AppendLine(inv, $"      <stop offset=\"0%\" stop-color=\"{Esc(n.FillHex)}\" />");
                sb.AppendLine(inv, $"      <stop offset=\"100%\" stop-color=\"{Esc(n.GradientEndHex!)}\" />");
                sb.AppendLine("    </radialGradient>");
            }
            else
            {
                var rad = n.GradientAngle * Math.PI / 180.0;
                var x1 = Math.Round(50 - Math.Cos(rad) * 50, 1);
                var y1 = Math.Round(50 - Math.Sin(rad) * 50, 1);
                var x2 = Math.Round(50 + Math.Cos(rad) * 50, 1);
                var y2 = Math.Round(50 + Math.Sin(rad) * 50, 1);
                sb.AppendLine(inv, $"    <linearGradient id=\"grad_{n.Id}\" x1=\"{x1:0.#}%\" y1=\"{y1:0.#}%\" x2=\"{x2:0.#}%\" y2=\"{y2:0.#}%\">");
                sb.AppendLine(inv, $"      <stop offset=\"0%\" stop-color=\"{Esc(n.FillHex)}\" />");
                sb.AppendLine(inv, $"      <stop offset=\"100%\" stop-color=\"{Esc(n.GradientEndHex!)}\" />");
                sb.AppendLine("    </linearGradient>");
            }
        }
        sb.AppendLine("  </defs>");
        if (!transparentBackground)
            sb.AppendLine(inv, $"  <rect x=\"{minX:0.##}\" y=\"{minY:0.##}\" width=\"{width:0.##}\" height=\"{height:0.##}\" fill=\"{Esc(page.BackgroundHex)}\" />");

        foreach (var node in page.Nodes.Where(n => n.IsVisible))
        {
            var opacityAttr = node.Opacity < 0.999 ? string.Format(inv, " opacity=\"{0:0.##}\"", node.Opacity) : string.Empty;
            var cx = node.X + node.Width / 2.0;
            var cy = node.Y + node.Height / 2.0;
            var transform = Math.Abs(node.Rotation) > 0.01
                ? string.Format(inv, " transform=\"rotate({0:0.##} {1:0.##} {2:0.##})\"", node.Rotation, cx, cy)
                : string.Empty;
            var filter = node.HasShadow && !node.IsConnector ? $" filter=\"url(#sh_{node.Id})\"" : string.Empty;
            var parentClipFrame = !string.IsNullOrEmpty(node.ParentId)
                ? page.Nodes.FirstOrDefault(f => f.IsFrame && f.IsVisible && f.ClipContent && string.Equals(f.Id, node.ParentId, StringComparison.Ordinal))
                : null;
            var clipAttr = parentClipFrame is not null ? $" clip-path=\"url(#clip_{parentClipFrame.Id})\"" : string.Empty;

            sb.AppendLine(inv, $"  <g id=\"{Esc(node.Id)}\" data-name=\"{Esc(node.Name)}\"{opacityAttr}{transform}{filter}{clipAttr}>");

            if (node.IsConnector)
            {
                AppendConnectorSvg(sb, page, node);
            }
            else
            {
                AppendShapeSvg(sb, node);
            }

            sb.AppendLine("  </g>");
        }

        sb.AppendLine("</svg>");
        return sb.ToString();
    }

    private static void AppendShapeSvg(StringBuilder sb, DesignNode n)
    {
        var inv = CultureInfo.InvariantCulture;
        var fill = !string.IsNullOrWhiteSpace(n.GradientEndHex) ? $"url(#grad_{n.Id})" : (string.IsNullOrWhiteSpace(n.FillHex) ? "none" : Esc(n.FillHex));
        var stroke = n.StrokeWidth > 0 && !string.IsNullOrWhiteSpace(n.StrokeHex) ? Esc(n.StrokeHex) : "none";
        var dash = n.StrokeDash switch
        {
            "Dashed" => " stroke-dasharray=\"8 5\"",
            "Dotted" => " stroke-dasharray=\"2 4\"",
            _ => string.Empty
        };

        switch (n.Kind)
        {
            case DesignNodeKind.Ellipse:
                sb.AppendLine(inv, $"    <ellipse cx=\"{n.X + n.Width / 2:0.##}\" cy=\"{n.Y + n.Height / 2:0.##}\" rx=\"{n.Width / 2:0.##}\" ry=\"{n.Height / 2:0.##}\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"{n.StrokeWidth:0.##}\"{dash} />");
                break;
            case DesignNodeKind.Document:
            {
                var waveH = Math.Min(14, n.Height * 0.16);
                var right = n.X + n.Width;
                var bot = n.Y + n.Height;
                var midX = n.X + n.Width / 2.0;
                sb.AppendLine(inv, $"    <path d=\"M {n.X:0.##} {n.Y:0.##} L {right:0.##} {n.Y:0.##} L {right:0.##} {bot - waveH:0.##} Q {n.X + n.Width * 0.75:0.##} {bot - waveH * 2.2:0.##} {midX:0.##} {bot - waveH:0.##} Q {n.X + n.Width * 0.25:0.##} {bot + waveH * 0.3:0.##} {n.X:0.##} {bot - waveH:0.##} Z\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"{n.StrokeWidth:0.##}\"{dash} />");
                break;
            }
            case DesignNodeKind.Cloud:
            {
                var x = n.X; var y = n.Y; var w = n.Width; var h = n.Height;
                sb.AppendLine(inv, $"    <path d=\"M {x + w * 0.22:0.##} {y + h * 0.88:0.##} C {x + w * 0.04:0.##} {y + h * 0.88:0.##} {x + w * 0.02:0.##} {y + h * 0.44:0.##} {x + w * 0.20:0.##} {y + h * 0.42:0.##} C {x + w * 0.22:0.##} {y + h * 0.10:0.##} {x + w * 0.62:0.##} {y + h * 0.06:0.##} {x + w * 0.70:0.##} {y + h * 0.34:0.##} C {x + w * 0.96:0.##} {y + h * 0.32:0.##} {x + w * 0.98:0.##} {y + h * 0.88:0.##} {x + w * 0.78:0.##} {y + h * 0.88:0.##} Z\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"{n.StrokeWidth:0.##}\"{dash} />");
                break;
            }
            case DesignNodeKind.Diamond:
                sb.AppendLine(inv, $"    <polygon points=\"{n.X + n.Width / 2:0.##},{n.Y:0.##} {n.X + n.Width:0.##},{n.Y + n.Height / 2:0.##} {n.X + n.Width / 2:0.##},{n.Y + n.Height:0.##} {n.X:0.##},{n.Y + n.Height / 2:0.##}\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"{n.StrokeWidth:0.##}\"{dash} />");
                break;
            case DesignNodeKind.Parallelogram:
            {
                var skew = Math.Min(24, n.Width * 0.16);
                sb.AppendLine(inv, $"    <polygon points=\"{n.X + skew:0.##},{n.Y:0.##} {n.X + n.Width:0.##},{n.Y:0.##} {n.X + n.Width - skew:0.##},{n.Y + n.Height:0.##} {n.X:0.##},{n.Y + n.Height:0.##}\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"{n.StrokeWidth:0.##}\"{dash} />");
                break;
            }
            case DesignNodeKind.Cylinder:
            {
                var ry = Math.Min(14, n.Height * 0.18);
                var rx = n.Width / 2.0;
                var cx = n.X + rx;
                var topY = n.Y + ry;
                var botY = n.Y + n.Height - ry;
                sb.AppendLine(inv, $"    <path d=\"M {n.X:0.##} {topY:0.##} A {rx:0.##} {ry:0.##} 0 0 1 {n.X + n.Width:0.##} {topY:0.##} L {n.X + n.Width:0.##} {botY:0.##} A {rx:0.##} {ry:0.##} 0 0 1 {n.X:0.##} {botY:0.##} Z\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"{n.StrokeWidth:0.##}\"{dash} />");
                sb.AppendLine(inv, $"    <ellipse cx=\"{cx:0.##}\" cy=\"{topY:0.##}\" rx=\"{rx:0.##}\" ry=\"{ry:0.##}\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"{n.StrokeWidth:0.##}\" />");
                break;
            }
            case DesignNodeKind.Path when n.BezierAnchors.Count >= 2:
            {
                var d = new StringBuilder();
                var contourStart = 0;
                var hasMultiContour = false;
                for (var i = 0; i <= n.BezierAnchors.Count; i++)
                {
                    var isBreak = i == n.BezierAnchors.Count || (i > contourStart && n.BezierAnchors[i].IsSubPathStart);
                    if (!isBreak) continue;
                    if (i - contourStart >= 2)
                    {
                        if (d.Length > 0) { d.Append(' '); hasMultiContour = true; }
                        var a0 = n.BezierAnchors[contourStart];
                        d.AppendFormat(inv, "M {0:0.##} {1:0.##}", n.X + a0.X, n.Y + a0.Y);
                        for (var j = contourStart + 1; j < i; j++)
                        {
                            var prev = n.BezierAnchors[j - 1];
                            var cur = n.BezierAnchors[j];
                            if (DesignVectorEngine.IsStraightSegment(prev, cur))
                                d.AppendFormat(inv, " L {0:0.##} {1:0.##}", n.X + cur.X, n.Y + cur.Y);
                            else
                                d.AppendFormat(inv, " C {0:0.##} {1:0.##}, {2:0.##} {3:0.##}, {4:0.##} {5:0.##}",
                                    n.X + prev.X + prev.OutDx, n.Y + prev.Y + prev.OutDy,
                                    n.X + cur.X + cur.InDx, n.Y + cur.Y + cur.InDy,
                                    n.X + cur.X, n.Y + cur.Y);
                        }
                        if (n.IsClosedPath)
                        {
                            var last = n.BezierAnchors[i - 1];
                            if (!DesignVectorEngine.IsStraightSegment(last, a0))
                                d.AppendFormat(inv, " C {0:0.##} {1:0.##}, {2:0.##} {3:0.##}, {4:0.##} {5:0.##}",
                                    n.X + last.X + last.OutDx, n.Y + last.Y + last.OutDy,
                                    n.X + a0.X + a0.InDx, n.Y + a0.Y + a0.InDy,
                                    n.X + a0.X, n.Y + a0.Y);
                            d.Append(" Z");
                        }
                    }
                    contourStart = i;
                }
                var fillRule = hasMultiContour ? " fill-rule=\"evenodd\"" : string.Empty;
                sb.AppendLine(inv, $"    <path d=\"{d}\" fill=\"{(n.IsClosedPath ? fill : "none")}\"{fillRule} stroke=\"{stroke}\" stroke-width=\"{Math.Max(1.5, n.StrokeWidth):0.##}\" stroke-linecap=\"round\" stroke-linejoin=\"round\"{dash} />");
                break;
            }
            case DesignNodeKind.Path when n.Points.Count >= 2:
            {
                var d = new StringBuilder();
                for (var i = 0; i < n.Points.Count; i++)
                {
                    var p = n.Points[i];
                    d.AppendFormat(inv, i == 0 ? "M {0:0.##} {1:0.##}" : " L {0:0.##} {1:0.##}", n.X + p.X, n.Y + p.Y);
                }
                if (n.IsClosedPath) d.Append(" Z");
                sb.AppendLine(inv, $"    <path d=\"{d}\" fill=\"{(n.IsClosedPath ? fill : "none")}\" stroke=\"{stroke}\" stroke-width=\"{Math.Max(1.5, n.StrokeWidth):0.##}\" stroke-linecap=\"round\" stroke-linejoin=\"round\"{dash} />");
                break;
            }
            case DesignNodeKind.Image when !string.IsNullOrEmpty(n.ImageBase64):
                sb.AppendLine(inv, $"    <image x=\"{n.X:0.##}\" y=\"{n.Y:0.##}\" width=\"{n.Width:0.##}\" height=\"{n.Height:0.##}\" href=\"data:image/png;base64,{n.ImageBase64}\" preserveAspectRatio=\"xMidYMid meet\" />");
                break;
            case DesignNodeKind.Text:
                break;
            default:
            {
                var rx = n.Kind == DesignNodeKind.Pill ? n.Height / 2.0 : n.CornerRadius;
                sb.AppendLine(inv, $"    <rect x=\"{n.X:0.##}\" y=\"{n.Y:0.##}\" width=\"{n.Width:0.##}\" height=\"{n.Height:0.##}\" rx=\"{rx:0.##}\" ry=\"{rx:0.##}\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"{n.StrokeWidth:0.##}\"{dash} />");
                if (n.Kind == DesignNodeKind.StickyNote)
                {
                    const double fold = 14;
                    sb.AppendLine(inv, $"    <polygon points=\"{n.X + n.Width - fold:0.##},{n.Y + n.Height:0.##} {n.X + n.Width:0.##},{n.Y + n.Height - fold:0.##} {n.X + n.Width - fold:0.##},{n.Y + n.Height - fold:0.##}\" fill=\"rgba(0,0,0,0.22)\" />");
                }
                if (n.Kind == DesignNodeKind.Frame)
                {
                    sb.AppendLine(inv, $"    <text x=\"{n.X + 4:0.##}\" y=\"{n.Y - 8:0.##}\" fill=\"#94A3B8\" font-family=\"{Esc(n.FontFamily)}, sans-serif\" font-size=\"12\" font-weight=\"600\">{Esc(n.Name)}</text>");
                }
                break;
            }
        }

        if (!string.IsNullOrWhiteSpace(n.Text) && n.Kind != DesignNodeKind.Frame)
        {
            var anchor = n.TextAlign switch { "Left" => "start", "Right" => "end", _ => "middle" };
            var tx = n.TextAlign switch { "Left" => n.X + 12, "Right" => n.X + n.Width - 12, _ => n.X + n.Width / 2.0 };
            var lines = n.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            var lineH = n.FontSize * 1.35;
            var startY = n.Y + n.Height / 2.0 - (lines.Length - 1) * lineH / 2.0 + n.FontSize * 0.35;
            var fw = n.Bold ? "700" : "400";
            var fs = n.Italic ? "italic" : "normal";
            for (var i = 0; i < lines.Length; i++)
            {
                sb.AppendLine(inv, $"    <text x=\"{tx:0.##}\" y=\"{startY + i * lineH:0.##}\" text-anchor=\"{anchor}\" fill=\"{Esc(n.TextColorHex)}\" font-family=\"{Esc(n.FontFamily)}, sans-serif\" font-size=\"{n.FontSize:0.##}\" font-weight=\"{fw}\" font-style=\"{fs}\">{Esc(lines[i])}</text>");
            }
        }
    }

    private static void AppendConnectorSvg(StringBuilder sb, DesignPage page, DesignNode n)
    {
        var inv = CultureInfo.InvariantCulture;
        var route = DesignLayoutEngine.ComputeConnectorRoute(page, n);
        if (route.Points.Count < 2) return;

        var ptsStr = string.Join(" ", route.Points.Select(p => string.Format(inv, "{0:0.##},{1:0.##}", p.X, p.Y)));
        var stroke = string.IsNullOrWhiteSpace(n.StrokeHex) ? "#94A3B8" : Esc(n.StrokeHex);
        var dash = n.StrokeDash switch
        {
            "Dashed" => " stroke-dasharray=\"7 5\"",
            "Dotted" => " stroke-dasharray=\"2 4\"",
            _ => string.Empty
        };
        sb.AppendLine(inv, $"    <polyline points=\"{ptsStr}\" fill=\"none\" stroke=\"{stroke}\" stroke-width=\"{Math.Max(1.2, n.StrokeWidth):0.##}\" stroke-linecap=\"round\" stroke-linejoin=\"round\"{dash} />");

        if (n.EndArrow != ArrowHeadStyle.None)
        {
            var tip = route.Points[^1];
            AppendArrowSvg(sb, tip, route.EndAngleRadians, n.EndArrow, stroke);
        }
        if (n.StartArrow != ArrowHeadStyle.None)
        {
            var tip = route.Points[0];
            AppendArrowSvg(sb, tip, route.StartAngleRadians, n.StartArrow, stroke);
        }

        if (!string.IsNullOrWhiteSpace(n.Text))
        {
            var lp = route.LabelPosition;
            var w = Math.Max(36, n.Text.Length * 7.2 + 14);
            sb.AppendLine(inv, $"    <rect x=\"{lp.X - w / 2:0.##}\" y=\"{lp.Y - 11:0.##}\" width=\"{w:0.##}\" height=\"22\" rx=\"6\" fill=\"{Esc(page.BackgroundHex)}\" stroke=\"{stroke}\" stroke-width=\"1\" />");
            sb.AppendLine(inv, $"    <text x=\"{lp.X:0.##}\" y=\"{lp.Y + 4:0.##}\" text-anchor=\"middle\" fill=\"{Esc(n.TextColorHex)}\" font-family=\"{Esc(n.FontFamily)}, sans-serif\" font-size=\"{Math.Max(10, n.FontSize):0.##}\">{Esc(n.Text)}</text>");
        }
    }

    private static void AppendArrowSvg(StringBuilder sb, DesignPoint tip, double angle, ArrowHeadStyle style, string color)
    {
        var inv = CultureInfo.InvariantCulture;
        const double len = 11;
        const double spread = 0.45;
        var p1 = new DesignPoint(tip.X - len * Math.Cos(angle - spread), tip.Y - len * Math.Sin(angle - spread));
        var p2 = new DesignPoint(tip.X - len * Math.Cos(angle + spread), tip.Y - len * Math.Sin(angle + spread));

        if (style == ArrowHeadStyle.Circle)
        {
            sb.AppendLine(inv, $"    <circle cx=\"{tip.X:0.##}\" cy=\"{tip.Y:0.##}\" r=\"4.5\" fill=\"{color}\" />");
        }
        else if (style == ArrowHeadStyle.Diamond)
        {
            var back = new DesignPoint(tip.X - len * 1.45 * Math.Cos(angle), tip.Y - len * 1.45 * Math.Sin(angle));
            var mid1 = new DesignPoint(tip.X - len * 0.72 * Math.Cos(angle - spread), tip.Y - len * 0.72 * Math.Sin(angle - spread));
            var mid2 = new DesignPoint(tip.X - len * 0.72 * Math.Cos(angle + spread), tip.Y - len * 0.72 * Math.Sin(angle + spread));
            sb.AppendLine(inv, $"    <polygon points=\"{tip.X:0.##},{tip.Y:0.##} {mid1.X:0.##},{mid1.Y:0.##} {back.X:0.##},{back.Y:0.##} {mid2.X:0.##},{mid2.Y:0.##}\" fill=\"{color}\" />");
        }
        else if (style == ArrowHeadStyle.FilledArrow)
        {
            sb.AppendLine(inv, $"    <polygon points=\"{tip.X:0.##},{tip.Y:0.##} {p1.X:0.##},{p1.Y:0.##} {p2.X:0.##},{p2.Y:0.##}\" fill=\"{color}\" />");
        }
        else
        {
            sb.AppendLine(inv, $"    <polyline points=\"{p1.X:0.##},{p1.Y:0.##} {tip.X:0.##},{tip.Y:0.##} {p2.X:0.##},{p2.Y:0.##}\" fill=\"none\" stroke=\"{color}\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\" />");
        }
    }

    public static DesignDocumentModel ImportSvg(string svgText, string title = "Imported SVG")
    {
        var docModel = new DesignDocumentModel { Title = title, Pages = [new DesignPage { Name = title }] };
        var page = docModel.Pages[0];
        if (string.IsNullOrWhiteSpace(svgText)) return docModel;

        try
        {
            var xdoc = XDocument.Parse(svgText);
            var root = xdoc.Root;
            if (root is null) return docModel;

            var idx = 1;
            foreach (var elem in root.Descendants())
            {
                var tag = elem.Name.LocalName.ToLowerInvariant();
                if (tag == "rect")
                {
                    var x = ParseDouble(elem.Attribute("x")?.Value, 0);
                    var y = ParseDouble(elem.Attribute("y")?.Value, 0);
                    var w = ParseDouble(elem.Attribute("width")?.Value, 120);
                    var h = ParseDouble(elem.Attribute("height")?.Value, 60);
                    if (w < 1 || h < 1) continue;
                    // Skip giant full-canvas background rect
                    if (idx == 1 && page.Nodes.Count == 0 && w >= 800 && h >= 600 && elem.Attribute("stroke") is null)
                    {
                        var bg = elem.Attribute("fill")?.Value;
                        if (!string.IsNullOrWhiteSpace(bg) && bg.StartsWith('#'))
                            page.BackgroundHex = bg;
                        continue;
                    }
                    page.Nodes.Add(new DesignNode
                    {
                        Name = elem.Attribute("id")?.Value ?? $"Rect {idx++}",
                        Kind = DesignNodeKind.Rectangle,
                        X = x, Y = y, Width = w, Height = h,
                        CornerRadius = ParseDouble(elem.Attribute("rx")?.Value, 0),
                        FillHex = NormalizeSvgColor(elem.Attribute("fill")?.Value, "#1E293B"),
                        StrokeHex = NormalizeSvgColor(elem.Attribute("stroke")?.Value, "#4F8CFF"),
                        StrokeWidth = ParseDouble(elem.Attribute("stroke-width")?.Value, 1.5)
                    });
                }
                else if (tag is "ellipse" or "circle")
                {
                    var cx = ParseDouble(elem.Attribute("cx")?.Value, 80);
                    var cy = ParseDouble(elem.Attribute("cy")?.Value, 80);
                    var rx = tag == "circle" ? ParseDouble(elem.Attribute("r")?.Value, 40) : ParseDouble(elem.Attribute("rx")?.Value, 60);
                    var ry = tag == "circle" ? rx : ParseDouble(elem.Attribute("ry")?.Value, 40);
                    page.Nodes.Add(new DesignNode
                    {
                        Name = elem.Attribute("id")?.Value ?? $"Ellipse {idx++}",
                        Kind = DesignNodeKind.Ellipse,
                        X = cx - rx, Y = cy - ry, Width = rx * 2, Height = ry * 2,
                        FillHex = NormalizeSvgColor(elem.Attribute("fill")?.Value, "#312E81"),
                        StrokeHex = NormalizeSvgColor(elem.Attribute("stroke")?.Value, "#A78BFA"),
                        StrokeWidth = ParseDouble(elem.Attribute("stroke-width")?.Value, 1.5)
                    });
                }
                else if (tag == "line")
                {
                    var x1 = ParseDouble(elem.Attribute("x1")?.Value, 0);
                    var y1 = ParseDouble(elem.Attribute("y1")?.Value, 0);
                    var x2 = ParseDouble(elem.Attribute("x2")?.Value, 120);
                    var y2 = ParseDouble(elem.Attribute("y2")?.Value, 0);
                    page.Nodes.Add(new DesignNode
                    {
                        Name = $"Line {idx++}",
                        Kind = DesignNodeKind.Connector,
                        X = x1, Y = y1, EndX = x2, EndY = y2,
                        Routing = ConnectorRouting.Straight,
                        StrokeHex = NormalizeSvgColor(elem.Attribute("stroke")?.Value, "#94A3B8"),
                        StrokeWidth = ParseDouble(elem.Attribute("stroke-width")?.Value, 2)
                    });
                }
                else if (tag == "text")
                {
                    var txt = elem.Value.Trim();
                    if (string.IsNullOrEmpty(txt)) continue;
                    var x = ParseDouble(elem.Attribute("x")?.Value, 40);
                    var y = ParseDouble(elem.Attribute("y")?.Value, 40);
                    var fs = ParseDouble(elem.Attribute("font-size")?.Value, 14);
                    page.Nodes.Add(new DesignNode
                    {
                        Name = txt.Length > 20 ? txt[..20] : txt,
                        Kind = DesignNodeKind.Text,
                        X = x - 60, Y = y - fs, Width = Math.Max(120, txt.Length * fs * 0.65), Height = fs * 2,
                        Text = txt,
                        FontSize = fs,
                        TextColorHex = NormalizeSvgColor(elem.Attribute("fill")?.Value, "#F8FAFC"),
                        FillHex = "transparent",
                        StrokeWidth = 0
                    });
                }
            }
        }
        catch
        {
            // Return best-effort parsed nodes
        }

        return docModel;
    }

    public static byte[] RenderPageToPng(DesignPage page, double scale = 2.0, DesignNode? clipFrame = null, bool transparentBackground = false)
    {
        var (minX, minY, width, height) = clipFrame is not null
            ? (clipFrame.X, clipFrame.Y, Math.Max(100, clipFrame.Width), Math.Max(100, clipFrame.Height))
            : GetPageBounds(page);

        var clampedScale = Math.Clamp(scale, 0.5, 4.0);
        var pxW = Math.Clamp((int)Math.Ceiling(width * clampedScale), 64, 4096);
        var pxH = Math.Clamp((int)Math.Ceiling(height * clampedScale), 64, 4096);
        var actualScale = Math.Min(pxW / width, pxH / height);

        using var bmp = new SKBitmap(new SKImageInfo(pxW, pxH, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(transparentBackground ? SKColors.Transparent : ParseSkColor(clipFrame?.FillHex ?? page.BackgroundHex, new SKColor(15, 18, 24)));
        canvas.Scale((float)actualScale);
        canvas.Translate((float)-minX, (float)-minY);

        foreach (var node in page.Nodes.Where(n => n.IsVisible))
        {
            if (clipFrame is not null && ReferenceEquals(node, clipFrame))
                continue;
            DrawNodeSkia(canvas, page, node);
        }

        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public static byte[] RenderNodesToPng(DesignPage page, IEnumerable<string> nodeIds, double scale = 2.0, bool transparentBackground = true)
    {
        var idSet = nodeIds.ToHashSet(StringComparer.Ordinal);
        var selected = page.Nodes.Where(n => n.IsVisible && idSet.Contains(n.Id)).ToList();
        if (selected.Count == 0)
            return RenderPageToPng(page, scale, null, transparentBackground);

        var tempPage = new DesignPage { Name = page.Name, BackgroundHex = page.BackgroundHex, Nodes = selected };
        return RenderPageToPng(tempPage, scale, null, transparentBackground);
    }

    private static void DrawNodeSkia(SKCanvas canvas, DesignPage page, DesignNode n)
    {
        canvas.Save();
        if (!string.IsNullOrEmpty(n.ParentId) &&
            page.Nodes.FirstOrDefault(f => f.IsFrame && f.IsVisible && f.ClipContent && string.Equals(f.Id, n.ParentId, StringComparison.Ordinal)) is { } clipFrame)
        {
            var clipRect = new SKRect((float)clipFrame.X, (float)clipFrame.Y, (float)(clipFrame.X + clipFrame.Width), (float)(clipFrame.Y + clipFrame.Height));
            canvas.ClipRoundRect(new SKRoundRect(clipRect, (float)clipFrame.CornerRadius), SKClipOperation.Intersect, true);
        }

        if (Math.Abs(n.Rotation) > 0.01 && !n.IsConnector)
        {
            canvas.RotateDegrees((float)n.Rotation, (float)(n.X + n.Width / 2.0), (float)(n.Y + n.Height / 2.0));
        }

        var alpha = (byte)Math.Clamp((int)(n.Opacity * 255), 0, 255);
        if (n.IsConnector)
        {
            var route = DesignLayoutEngine.ComputeConnectorRoute(page, n);
            if (route.Points.Count >= 2)
            {
                using var pb = new SKPathBuilder();
                pb.MoveTo((float)route.Points[0].X, (float)route.Points[0].Y);
                for (var i = 1; i < route.Points.Count; i++)
                    pb.LineTo((float)route.Points[i].X, (float)route.Points[i].Y);
                using var path = pb.Detach();

                var strokeCol = ParseSkColor(n.StrokeHex, new SKColor(148, 163, 184)).WithAlpha(alpha);
                using var strokePaint = new SKPaint
                {
                    Style = SKPaintStyle.Stroke,
                    Color = strokeCol,
                    StrokeWidth = (float)Math.Max(1.2, n.StrokeWidth),
                    IsAntialias = true,
                    StrokeCap = SKStrokeCap.Round,
                    StrokeJoin = SKStrokeJoin.Round
                };
                if (n.StrokeDash == "Dashed")
                    strokePaint.PathEffect = SKPathEffect.CreateDash([8, 5], 0);
                else if (n.StrokeDash == "Dotted")
                    strokePaint.PathEffect = SKPathEffect.CreateDash([2, 4], 0);

                canvas.DrawPath(path, strokePaint);
                if (n.EndArrow != ArrowHeadStyle.None)
                    DrawArrowSkia(canvas, route.Points[^1], route.EndAngleRadians, n.EndArrow, strokeCol);
                if (n.StartArrow != ArrowHeadStyle.None)
                    DrawArrowSkia(canvas, route.Points[0], route.StartAngleRadians, n.StartArrow, strokeCol);

                if (!string.IsNullOrWhiteSpace(n.Text))
                {
                    using var font = new SKFont(SKTypeface.Default, (float)Math.Max(10, n.FontSize));
                    var tw = font.MeasureText(n.Text);
                    var pill = new SKRect(
                        (float)(route.LabelPosition.X - tw / 2 - 8),
                        (float)(route.LabelPosition.Y - 11),
                        (float)(route.LabelPosition.X + tw / 2 + 8),
                        (float)(route.LabelPosition.Y + 11));
                    using var pillBg = new SKPaint { Color = ParseSkColor(page.BackgroundHex, new SKColor(15, 18, 24)), IsAntialias = true };
                    canvas.DrawRoundRect(pill, 6, 6, pillBg);
                    using var pillBorder = new SKPaint { Style = SKPaintStyle.Stroke, Color = strokeCol, StrokeWidth = 1, IsAntialias = true };
                    canvas.DrawRoundRect(pill, 6, 6, pillBorder);
                    using var txtPaint = new SKPaint { Color = ParseSkColor(n.TextColorHex, SKColors.White).WithAlpha(alpha), IsAntialias = true };
                    canvas.DrawText(n.Text, (float)route.LabelPosition.X, (float)route.LabelPosition.Y + (float)(n.FontSize * 0.35), SKTextAlign.Center, font, txtPaint);
                }
            }
            canvas.Restore();
            return;
        }

        var rect = new SKRect((float)n.X, (float)n.Y, (float)(n.X + n.Width), (float)(n.Y + n.Height));
        using var fillPaint = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true };
        var hasFill = !string.IsNullOrWhiteSpace(n.FillHex) && !string.Equals(n.FillHex, "transparent", StringComparison.OrdinalIgnoreCase) && n.Kind != DesignNodeKind.Text;
        if (hasFill)
        {
            var c1 = ParseSkColor(n.FillHex, new SKColor(30, 41, 59)).WithAlpha(alpha);
            if (!string.IsNullOrWhiteSpace(n.GradientEndHex))
            {
                var c2 = ParseSkColor(n.GradientEndHex, c1).WithAlpha(alpha);
                if (n.GradientKind == DesignGradientKind.Radial)
                {
                    var radius = Math.Max(1f, Math.Max(rect.Width, rect.Height) * 0.5f);
                    fillPaint.Shader = SKShader.CreateRadialGradient(
                        new SKPoint(rect.MidX, rect.MidY),
                        radius,
                        [c1, c2],
                        SKShaderTileMode.Clamp);
                }
                else
                {
                    var rad = n.GradientAngle * Math.PI / 180.0;
                    var dx = (float)(Math.Cos(rad) * rect.Width * 0.5);
                    var dy = (float)(Math.Sin(rad) * rect.Height * 0.5);
                    fillPaint.Shader = SKShader.CreateLinearGradient(
                        new SKPoint(rect.MidX - dx, rect.MidY - dy),
                        new SKPoint(rect.MidX + dx, rect.MidY + dy),
                        [c1, c2],
                        SKShaderTileMode.Clamp);
                }
            }
            else
            {
                fillPaint.Color = c1;
            }
            if (n.HasShadow)
            {
                fillPaint.ImageFilter = SKImageFilter.CreateDropShadow((float)n.ShadowOffsetX, (float)n.ShadowOffsetY, (float)(n.ShadowBlur / 2.0), (float)(n.ShadowBlur / 2.0), ParseSkColor(n.ShadowColorHex, new SKColor(0, 0, 0, 90)));
            }
        }

        var hasStroke = n.StrokeWidth > 0 && !string.IsNullOrWhiteSpace(n.StrokeHex) && !string.Equals(n.StrokeHex, "transparent", StringComparison.OrdinalIgnoreCase);
        using var strokePaint2 = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            Color = ParseSkColor(n.StrokeHex, new SKColor(79, 140, 255)).WithAlpha(alpha),
            StrokeWidth = (float)n.StrokeWidth,
            IsAntialias = true
        };
        if (n.StrokeDash == "Dashed")
            strokePaint2.PathEffect = SKPathEffect.CreateDash([8, 5], 0);
        else if (n.StrokeDash == "Dotted")
            strokePaint2.PathEffect = SKPathEffect.CreateDash([2, 4], 0);

        switch (n.Kind)
        {
            case DesignNodeKind.Ellipse:
                if (hasFill) canvas.DrawOval(rect, fillPaint);
                if (hasStroke) canvas.DrawOval(rect, strokePaint2);
                break;
            case DesignNodeKind.Parallelogram:
            {
                var skew = Math.Min(22f, rect.Width * 0.16f);
                using var pb = new SKPathBuilder();
                pb.MoveTo(rect.Left + skew, rect.Top);
                pb.LineTo(rect.Right, rect.Top);
                pb.LineTo(rect.Right - skew, rect.Bottom);
                pb.LineTo(rect.Left, rect.Bottom);
                pb.Close();
                using var p = pb.Detach();
                if (hasFill) canvas.DrawPath(p, fillPaint);
                if (hasStroke) canvas.DrawPath(p, strokePaint2);
                break;
            }
            case DesignNodeKind.Document:
            {
                var waveH = Math.Min(14f, rect.Height * 0.16f);
                using var pb = new SKPathBuilder();
                pb.MoveTo(rect.Left, rect.Top);
                pb.LineTo(rect.Right, rect.Top);
                pb.LineTo(rect.Right, rect.Bottom - waveH);
                pb.QuadTo(rect.Left + rect.Width * 0.75f, rect.Bottom - waveH * 2.2f, rect.MidX, rect.Bottom - waveH);
                pb.QuadTo(rect.Left + rect.Width * 0.25f, rect.Bottom + waveH * 0.3f, rect.Left, rect.Bottom - waveH);
                pb.Close();
                using var p = pb.Detach();
                if (hasFill) canvas.DrawPath(p, fillPaint);
                if (hasStroke) canvas.DrawPath(p, strokePaint2);
                break;
            }
            case DesignNodeKind.Cloud:
            {
                using var pb = new SKPathBuilder();
                pb.AddOval(new SKRect(rect.Left + rect.Width * 0.05f, rect.Top + rect.Height * 0.32f, rect.Left + rect.Width * 0.45f, rect.Bottom - rect.Height * 0.05f));
                pb.AddOval(new SKRect(rect.Left + rect.Width * 0.22f, rect.Top + rect.Height * 0.06f, rect.Left + rect.Width * 0.68f, rect.Bottom - rect.Height * 0.12f));
                pb.AddOval(new SKRect(rect.Left + rect.Width * 0.52f, rect.Top + rect.Height * 0.22f, rect.Right - rect.Width * 0.04f, rect.Bottom - rect.Height * 0.06f));
                pb.AddRoundRect(new SKRect(rect.Left + rect.Width * 0.12f, rect.Top + rect.Height * 0.42f, rect.Right - rect.Width * 0.10f, rect.Bottom - rect.Height * 0.04f), 14, 14);
                using var p = pb.Detach();
                if (hasFill) canvas.DrawPath(p, fillPaint);
                if (hasStroke) canvas.DrawPath(p, strokePaint2);
                break;
            }
            case DesignNodeKind.Diamond:
            {
                using var pb = new SKPathBuilder();
                pb.MoveTo(rect.MidX, rect.Top);
                pb.LineTo(rect.Right, rect.MidY);
                pb.LineTo(rect.MidX, rect.Bottom);
                pb.LineTo(rect.Left, rect.MidY);
                pb.Close();
                using var p = pb.Detach();
                if (hasFill) canvas.DrawPath(p, fillPaint);
                if (hasStroke) canvas.DrawPath(p, strokePaint2);
                break;
            }
            case DesignNodeKind.Cylinder:
            {
                var ry = Math.Min(14f, rect.Height * 0.18f);
                var body = new SKRect(rect.Left, rect.Top + ry, rect.Right, rect.Bottom - ry);
                if (hasFill)
                {
                    canvas.DrawRect(body, fillPaint);
                    canvas.DrawOval(new SKRect(rect.Left, rect.Bottom - ry * 2, rect.Right, rect.Bottom), fillPaint);
                    canvas.DrawOval(new SKRect(rect.Left, rect.Top, rect.Right, rect.Top + ry * 2), fillPaint);
                }
                if (hasStroke)
                {
                    canvas.DrawLine(rect.Left, rect.Top + ry, rect.Left, rect.Bottom - ry, strokePaint2);
                    canvas.DrawLine(rect.Right, rect.Top + ry, rect.Right, rect.Bottom - ry, strokePaint2);
                    canvas.DrawArc(new SKRect(rect.Left, rect.Bottom - ry * 2, rect.Right, rect.Bottom), 0, 180, false, strokePaint2);
                    canvas.DrawOval(new SKRect(rect.Left, rect.Top, rect.Right, rect.Top + ry * 2), strokePaint2);
                }
                break;
            }
            case DesignNodeKind.Path when n.BezierAnchors.Count >= 2:
            {
                using var pb = new SKPathBuilder();
                DesignVectorEngine.AppendBezierAnchorsToBuilder(pb, n.X, n.Y, n.BezierAnchors, n.IsClosedPath);
                using var p = pb.Detach();
                if (n.BezierAnchors.Any(a => a.IsSubPathStart))
                    p.FillType = SKPathFillType.EvenOdd;
                if (n.IsClosedPath && hasFill) canvas.DrawPath(p, fillPaint);
                if (hasStroke) canvas.DrawPath(p, strokePaint2);
                break;
            }
            case DesignNodeKind.Path when n.Points.Count >= 2:
            {
                using var pb = new SKPathBuilder();
                pb.MoveTo((float)(n.X + n.Points[0].X), (float)(n.Y + n.Points[0].Y));
                for (var i = 1; i < n.Points.Count; i++)
                    pb.LineTo((float)(n.X + n.Points[i].X), (float)(n.Y + n.Points[i].Y));
                if (n.IsClosedPath) pb.Close();
                using var p = pb.Detach();
                if (n.IsClosedPath && hasFill) canvas.DrawPath(p, fillPaint);
                if (hasStroke) canvas.DrawPath(p, strokePaint2);
                break;
            }
            case DesignNodeKind.Image when !string.IsNullOrEmpty(n.ImageBase64):
                try
                {
                    var bytes = Convert.FromBase64String(n.ImageBase64);
                    using var img = SKImage.FromEncodedData(bytes);
                    if (img is not null)
                        canvas.DrawImage(img, rect, SKSamplingOptions.Default, null);
                }
                catch { /* ignore corrupt image */ }
                break;
            case DesignNodeKind.Text:
                break;
            default:
            {
                var rad = n.Kind == DesignNodeKind.Pill ? rect.Height / 2f : (float)n.CornerRadius;
                if (hasFill) canvas.DrawRoundRect(rect, rad, rad, fillPaint);
                if (hasStroke) canvas.DrawRoundRect(rect, rad, rad, strokePaint2);
                if (n.Kind == DesignNodeKind.StickyNote)
                {
                    const float fold = 14f;
                    using var fb = new SKPathBuilder();
                    fb.MoveTo(rect.Right - fold, rect.Bottom);
                    fb.LineTo(rect.Right, rect.Bottom - fold);
                    fb.LineTo(rect.Right - fold, rect.Bottom - fold);
                    fb.Close();
                    using var fp = fb.Detach();
                    using var foldPaint = new SKPaint { Color = new SKColor(0, 0, 0, 55), Style = SKPaintStyle.Fill, IsAntialias = true };
                    canvas.DrawPath(fp, foldPaint);
                }
                if (n.Kind == DesignNodeKind.Frame)
                {
                    using var lblFont = new SKFont(SKTypeface.Default, 12f) { Embolden = true };
                    using var lblPaint = new SKPaint { Color = new SKColor(148, 163, 184), IsAntialias = true };
                    canvas.DrawText(n.Name, rect.Left + 4, rect.Top - 8, SKTextAlign.Left, lblFont, lblPaint);
                }
                break;
            }
        }

        if (!string.IsNullOrWhiteSpace(n.Text) && n.Kind != DesignNodeKind.Frame)
        {
            var tfStyle = new SKFontStyle(
                n.Bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
                SKFontStyleWidth.Normal,
                n.Italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
            using var typeface = SKTypeface.FromFamilyName(n.FontFamily, tfStyle) ?? SKTypeface.Default;
            using var font = new SKFont(typeface, (float)n.FontSize) { Embolden = n.Bold && typeface == SKTypeface.Default };
            using var txtPaint = new SKPaint { Color = ParseSkColor(n.TextColorHex, SKColors.White).WithAlpha(alpha), IsAntialias = true };
            var align = n.TextAlign switch { "Left" => SKTextAlign.Left, "Right" => SKTextAlign.Right, _ => SKTextAlign.Center };
            var tx = n.TextAlign switch { "Left" => rect.Left + 12, "Right" => rect.Right - 12, _ => rect.MidX };
            var lines = n.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            var lh = (float)(n.FontSize * 1.35);
            var startY = rect.MidY - (lines.Length - 1) * lh / 2f + (float)(n.FontSize * 0.35);
            for (var i = 0; i < lines.Length; i++)
                canvas.DrawText(lines[i], tx, startY + i * lh, align, font, txtPaint);
        }

        canvas.Restore();
    }

    private static void DrawArrowSkia(SKCanvas canvas, DesignPoint tip, double angle, ArrowHeadStyle style, SKColor color)
    {
        const double len = 11;
        const double spread = 0.45;
        var p1 = new SKPoint((float)(tip.X - len * Math.Cos(angle - spread)), (float)(tip.Y - len * Math.Sin(angle - spread)));
        var p2 = new SKPoint((float)(tip.X - len * Math.Cos(angle + spread)), (float)(tip.Y - len * Math.Sin(angle + spread)));
        var t = new SKPoint((float)tip.X, (float)tip.Y);

        if (style == ArrowHeadStyle.Circle)
        {
            using var p = new SKPaint { Color = color, IsAntialias = true };
            canvas.DrawCircle(t, 4.5f, p);
        }
        else if (style == ArrowHeadStyle.Diamond)
        {
            var back = new SKPoint((float)(tip.X - len * 1.45 * Math.Cos(angle)), (float)(tip.Y - len * 1.45 * Math.Sin(angle)));
            var mid1 = new SKPoint((float)(tip.X - len * 0.72 * Math.Cos(angle - spread)), (float)(tip.Y - len * 0.72 * Math.Sin(angle - spread)));
            var mid2 = new SKPoint((float)(tip.X - len * 0.72 * Math.Cos(angle + spread)), (float)(tip.Y - len * 0.72 * Math.Sin(angle + spread)));
            using var pb = new SKPathBuilder();
            pb.MoveTo(t); pb.LineTo(mid1); pb.LineTo(back); pb.LineTo(mid2); pb.Close();
            using var path = pb.Detach();
            using var p = new SKPaint { Color = color, Style = SKPaintStyle.Fill, IsAntialias = true };
            canvas.DrawPath(path, p);
        }
        else if (style == ArrowHeadStyle.FilledArrow)
        {
            using var pb = new SKPathBuilder();
            pb.MoveTo(t);
            pb.LineTo(p1);
            pb.LineTo(p2);
            pb.Close();
            using var path = pb.Detach();
            using var p = new SKPaint { Color = color, Style = SKPaintStyle.Fill, IsAntialias = true };
            canvas.DrawPath(path, p);
        }
        else
        {
            using var p = new SKPaint { Color = color, Style = SKPaintStyle.Stroke, StrokeWidth = 2f, IsAntialias = true, StrokeCap = SKStrokeCap.Round };
            canvas.DrawLine(p1, t, p);
            canvas.DrawLine(p2, t, p);
        }
    }

    public static void ExportPdf(DesignDocumentModel model, string outputPath)
    {
        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        using var pdf = new PdfDocument();
        pdf.Info.Title = model.Title;
        pdf.Info.Creator = "Folio Design";

        foreach (var page in model.Pages)
        {
            var frames = page.Nodes.Where(n => n.IsFrame && n.IsVisible).ToList();
            List<DesignNode?> targets = frames.Count > 0 ? frames.Cast<DesignNode?>().ToList() : [null];
            foreach (var frame in targets)
            {
                var pngBytes = RenderPageToPng(page, scale: 2.0, clipFrame: frame);
                using var ms = new MemoryStream(pngBytes);
                using var xImg = XImage.FromStream(ms);

                var pdfPage = pdf.AddPage();
                var wPt = xImg.PixelWidth * 72.0 / 144.0;
                var hPt = xImg.PixelHeight * 72.0 / 144.0;
                pdfPage.Width = XUnit.FromPoint(Math.Max(200, wPt));
                pdfPage.Height = XUnit.FromPoint(Math.Max(200, hPt));
                using var gfx = XGraphics.FromPdfPage(pdfPage);
                gfx.DrawImage(xImg, 0, 0, pdfPage.Width.Point, pdfPage.Height.Point);
            }
        }

        var tmp = outputPath + ".folio.tmp";
        pdf.Save(tmp);
        File.Move(tmp, outputPath, overwrite: true);
    }

    private static SKColor ParseSkColor(string? hex, SKColor fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        return SKColor.TryParse(hex, out var parsed) ? parsed : fallback;
    }

    private static string NormalizeSvgColor(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value) || string.Equals(value, "none", StringComparison.OrdinalIgnoreCase))
            return "transparent";
        return value.StartsWith('#') ? value : fallback;
    }

    private static double ParseDouble(string? s, double fallback)
        => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    private static string Esc(string text) => SecurityElement.Escape(text) ?? string.Empty;
}

public sealed class DesignToPdfConverter : IDocumentConverter
{
    public string SourceExtension => ".fdesign";
    public string TargetExtension => ".pdf";
    public string DisplayName => "Design (.fdesign) to PDF";

    public async Task ConvertAsync(ConversionRequest request, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        progress?.Report(0.2);
        var model = await DesignSerializer.LoadAsync(request.SourcePath, cancellationToken);
        progress?.Report(0.6);
        await Task.Run(() => DesignSerializer.ExportPdf(model, request.DestinationPath), cancellationToken);
        progress?.Report(1.0);
    }
}

public sealed class DesignToSvgConverter : IDocumentConverter
{
    public string SourceExtension => ".fdesign";
    public string TargetExtension => ".svg";
    public string DisplayName => "Design (.fdesign) to SVG";

    public async Task ConvertAsync(ConversionRequest request, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        progress?.Report(0.2);
        var model = await DesignSerializer.LoadAsync(request.SourcePath, cancellationToken);
        var page = model.Pages.FirstOrDefault() ?? new DesignPage();
        var svg = DesignSerializer.ExportSvg(page);
        var dir = Path.GetDirectoryName(request.DestinationPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(request.DestinationPath, svg, new UTF8Encoding(false), cancellationToken);
        progress?.Report(1.0);
    }
}
