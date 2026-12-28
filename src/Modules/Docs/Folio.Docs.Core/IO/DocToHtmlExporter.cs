using System.Globalization;
using System.Net;
using System.Text;
using Folio.Docs.Core.Models;
using Folio.Docs.Core.Parsing;

namespace Folio.Docs.Core.IO;

public static class DocToHtmlExporter
{
    public static void Export(string markdown, string title, string destinationPath)
    {
        var blocks = MarkdownParser.Parse(markdown);
        var sb = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        sb.AppendLine("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\">");
        sb.AppendLine(inv, $"<title>{WebUtility.HtmlEncode(title)}</title>");
        sb.AppendLine("<style>body{font-family:system-ui,-apple-system,Segoe UI,sans-serif;max-width:760px;margin:48px auto;padding:0 24px;line-height:1.65;color:#111827}h1,h2,h3{margin-top:1.5em}h1{border-bottom:1px solid #e5e7eb;padding-bottom:.3em}code{background:#f3f4f6;padding:2px 6px;border-radius:4px;font-size:.9em}pre{background:#f3f4f6;padding:16px;border-radius:8px;overflow:auto}pre code{background:none;padding:0}blockquote{border-left:3px solid #2563eb;margin:1em 0;padding:.4em 1em;color:#4b5563;background:#f8fafc}table{border-collapse:collapse;width:100%;margin:1em 0}th,td{border:1px solid #d1d5db;padding:8px 12px;text-align:left}th{background:#f3f4f6}hr{border:0;border-top:1px solid #e5e7eb;margin:1.5em 0}</style>");
        sb.AppendLine("</head><body>");

        foreach (var b in blocks)
        {
            switch (b)
            {
                case FrontmatterBlock fm:
                    sb.AppendLine("<div style=\"background:#f1f5f9;border-radius:8px;padding:10px 14px;margin-bottom:16px;font-size:.88em;color:#475569\">");
                    sb.AppendLine(string.Join(" &middot; ", fm.Fields.Select(f => $"<strong>{WebUtility.HtmlEncode(f.Key)}:</strong> {WebUtility.HtmlEncode(f.Value)}")));
                    sb.AppendLine("</div>");
                    break;
                case HeadingBlock h: sb.AppendLine(inv, $"<h{h.Level}>{RenderInlines(h.Inlines)}</h{h.Level}>"); break;
                case ParagraphBlock p: sb.AppendLine(inv, $"<p>{RenderInlines(p.Inlines)}</p>"); break;
                case QuoteBlock q: sb.AppendLine(inv, $"<blockquote>{RenderInlines(q.Inlines)}</blockquote>"); break;
                case CalloutBlock cb:
                {
                    var headingText = string.IsNullOrWhiteSpace(cb.Title) ? cb.Kind : $"{cb.Kind}: {cb.Title}";
                    if (cb.IsCollapsible)
                    {
                        var openAttr = cb.DefaultExpanded ? " open" : "";
                        sb.AppendLine(inv, $"<details{openAttr} style=\"border-left:4px solid #2563eb;padding:.5em 1em;background:#f8fafc;margin:1em 0\"><summary style=\"cursor:pointer;font-weight:700\">{WebUtility.HtmlEncode(headingText)}</summary><div style=\"margin-top:.4em\">{RenderInlines(cb.Inlines)}</div></details>");
                    }
                    else
                    {
                        sb.AppendLine(inv, $"<blockquote style=\"border-left-width:4px\"><strong>{WebUtility.HtmlEncode(headingText)}</strong><br>{RenderInlines(cb.Inlines)}</blockquote>");
                    }
                    break;
                }
                case FootnoteDefinitionBlock fn:
                    sb.AppendLine(inv, $"<p style=\"font-size:.88em;color:#64748b\"><sup>[{WebUtility.HtmlEncode(fn.Id)}]</sup> {RenderInlines(fn.Inlines)}</p>");
                    break;
                case BulletListBlock bl:
                    sb.AppendLine("<ul>");
                    for (var idx = 0; idx < bl.Items.Count; idx++)
                    {
                        var indent = bl.IndentLevels is not null && idx < bl.IndentLevels.Count ? bl.IndentLevels[idx] : 0;
                        var style = indent > 0 ? string.Create(inv, $" style=\"margin-left:{indent * 20}px\"") : string.Empty;
                        sb.AppendLine(inv, $"<li{style}>{RenderInlines(bl.Items[idx])}</li>");
                    }
                    sb.AppendLine("</ul>");
                    break;
                case OrderedListBlock ol:
                    sb.AppendLine("<ol>");
                    for (var idx = 0; idx < ol.Items.Count; idx++)
                    {
                        var indent = ol.IndentLevels is not null && idx < ol.IndentLevels.Count ? ol.IndentLevels[idx] : 0;
                        var style = indent > 0 ? string.Create(inv, $" style=\"margin-left:{indent * 20}px\"") : string.Empty;
                        sb.AppendLine(inv, $"<li{style}>{RenderInlines(ol.Items[idx])}</li>");
                    }
                    sb.AppendLine("</ol>");
                    break;
                case TaskListBlock tl:
                    sb.AppendLine("<ul style=\"list-style:none;padding-left:0\">");
                    foreach (var it in tl.Items) sb.AppendLine(inv, $"<li><input type=\"checkbox\" disabled {(it.IsChecked ? "checked" : "")}> {RenderInlines(it.Inlines)}</li>");
                    sb.AppendLine("</ul>");
                    break;
                case TableBlock tb:
                    sb.AppendLine("<table><thead><tr>");
                    for (var c = 0; c < tb.Headers.Count; c++)
                    {
                        var alignAttr = c < (tb.Alignments?.Count ?? 0) ? tb.Alignments![c] switch
                        {
                            TableColumnAlignment.Center => " style=\"text-align:center\"",
                            TableColumnAlignment.Right => " style=\"text-align:right\"",
                            _ => ""
                        } : "";
                        sb.Append(inv, $"<th{alignAttr}>{RenderInlines(MarkdownParser.ParseInlines(tb.Headers[c]))}</th>");
                    }
                    sb.AppendLine("</tr></thead><tbody>");
                    foreach (var r in tb.Rows)
                    {
                        sb.Append("<tr>");
                        for (var c = 0; c < r.Count; c++)
                        {
                            var alignAttr = c < (tb.Alignments?.Count ?? 0) ? tb.Alignments![c] switch
                            {
                                TableColumnAlignment.Center => " style=\"text-align:center\"",
                                TableColumnAlignment.Right => " style=\"text-align:right\"",
                                _ => ""
                            } : "";
                            sb.Append(inv, $"<td{alignAttr}>{RenderInlines(MarkdownParser.ParseInlines(r[c]))}</td>");
                        }
                        sb.AppendLine("</tr>");
                    }
                    sb.AppendLine("</tbody></table>");
                    break;
                case MathBlock mb:
                    sb.AppendLine(inv, $"<div class=\"math-block\" style=\"background:#f8fafc;border:1px solid #e2e8f0;border-radius:8px;padding:12px 16px;text-align:center;font-family:Georgia,serif;font-style:italic;margin:1em 0\">{WebUtility.HtmlEncode(mb.Expression)}</div>");
                    break;
                case TransclusionBlock tr:
                    sb.AppendLine(inv, $"<div style=\"border:1px dashed #8b5cf6;border-radius:8px;padding:10px 14px;margin:1em 0\"><strong>Embedded Note:</strong> {WebUtility.HtmlEncode(tr.Heading is not null ? $"{tr.Target}#{tr.Heading}" : tr.Target)}</div>");
                    break;
                case CodeBlock cb: sb.AppendLine(inv, $"<pre><code>{WebUtility.HtmlEncode(cb.Code)}</code></pre>"); break;
                case ImageBlock img: sb.AppendLine(inv, $"<p><img src=\"{WebUtility.HtmlEncode(SanitizeHref(img.Source))}\" alt=\"{WebUtility.HtmlEncode(img.AltText)}\" style=\"max-width:100%;border-radius:8px\"></p>"); break;
                case HorizontalRuleBlock: sb.AppendLine("<hr>"); break;
            }
        }

        sb.AppendLine("</body></html>");
        var fullDest = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(fullDest) ?? ".";
        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");
        try
        {
            File.WriteAllText(tempPath, sb.ToString(), new UTF8Encoding(false));
            File.Move(tempPath, fullDest, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* ignore */ }
            }
            throw;
        }
    }

    private static string SanitizeHref(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "#";
        var trimmed = url.Trim();
        if (trimmed.StartsWith('#') || trimmed.StartsWith('/')) return trimmed;
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            return uri.Scheme.ToLowerInvariant() is "http" or "https" or "mailto"
                ? trimmed
                : "#";
        }
        // Relative link: reject sneaky control chars or colons before first slash
        var colon = trimmed.IndexOf(':');
        var slash = trimmed.IndexOf('/');
        if (colon >= 0 && (slash < 0 || colon < slash))
            return "#";
        return trimmed;
    }

    private static string RenderInlines(IReadOnlyList<MarkdownInline> inlines)
    {
        var sb = new StringBuilder();
        foreach (var i in inlines)
        {
            sb.Append(i switch
            {
                TextInline t => WebUtility.HtmlEncode(t.Text),
                BoldInline b => $"<strong>{(b.Children is { Count: > 0 } ? RenderInlines(b.Children) : WebUtility.HtmlEncode(b.Text))}</strong>",
                ItalicInline it => $"<em>{(it.Children is { Count: > 0 } ? RenderInlines(it.Children) : WebUtility.HtmlEncode(it.Text))}</em>",
                BoldItalicInline bi => $"<strong><em>{(bi.Children is { Count: > 0 } ? RenderInlines(bi.Children) : WebUtility.HtmlEncode(bi.Text))}</em></strong>",
                StrikethroughInline st => $"<del>{(st.Children is { Count: > 0 } ? RenderInlines(st.Children) : WebUtility.HtmlEncode(st.Text))}</del>",
                HighlightInline hl => $"<mark>{(hl.Children is { Count: > 0 } ? RenderInlines(hl.Children) : WebUtility.HtmlEncode(hl.Text))}</mark>",
                CodeInline c => $"<code>{WebUtility.HtmlEncode(c.Text)}</code>",
                LinkInline lk => $"<a href=\"{WebUtility.HtmlEncode(SanitizeHref(lk.Url))}\">{WebUtility.HtmlEncode(lk.Text)}</a>",
                WikiLinkInline wl => $"<a href=\"#{WebUtility.HtmlEncode(wl.Target)}\">{WebUtility.HtmlEncode(wl.Display)}</a>",
                ImageInline img => $"<img src=\"{WebUtility.HtmlEncode(SanitizeHref(img.Source))}\" alt=\"{WebUtility.HtmlEncode(img.AltText)}\" style=\"max-height:1.8em;vertical-align:middle\">",
                TransclusionInline tr => $"<span>![[{WebUtility.HtmlEncode(tr.Heading is not null ? $"{tr.Target}#{tr.Heading}" : tr.Target)}]]</span>",
                FootnoteRefInline fn => $"<sup>[{WebUtility.HtmlEncode(fn.Id)}]</sup>",
                SuperscriptInline sup => $"<sup>{WebUtility.HtmlEncode(sup.Text)}</sup>",
                SubscriptInline sub => $"<sub>{WebUtility.HtmlEncode(sub.Text)}</sub>",
                MathInline m => $"<code>{WebUtility.HtmlEncode(m.Expression)}</code>",
                _ => string.Empty
            });
        }
        return sb.ToString();
    }
}
