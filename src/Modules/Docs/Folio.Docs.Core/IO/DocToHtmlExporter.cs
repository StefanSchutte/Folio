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
                case HeadingBlock h: sb.AppendLine(inv, $"<h{h.Level}>{RenderInlines(h.Inlines)}</h{h.Level}>"); break;
                case ParagraphBlock p: sb.AppendLine(inv, $"<p>{RenderInlines(p.Inlines)}</p>"); break;
                case QuoteBlock q: sb.AppendLine(inv, $"<blockquote>{RenderInlines(q.Inlines)}</blockquote>"); break;
                case BulletListBlock bl:
                    sb.AppendLine("<ul>");
                    foreach (var it in bl.Items) sb.AppendLine(inv, $"<li>{RenderInlines(it)}</li>");
                    sb.AppendLine("</ul>");
                    break;
                case OrderedListBlock ol:
                    sb.AppendLine("<ol>");
                    foreach (var it in ol.Items) sb.AppendLine(inv, $"<li>{RenderInlines(it)}</li>");
                    sb.AppendLine("</ol>");
                    break;
                case TaskListBlock tl:
                    sb.AppendLine("<ul style=\"list-style:none;padding-left:0\">");
                    foreach (var it in tl.Items) sb.AppendLine(inv, $"<li><input type=\"checkbox\" disabled {(it.IsChecked ? "checked" : "")}> {RenderInlines(it.Inlines)}</li>");
                    sb.AppendLine("</ul>");
                    break;
                case TableBlock tb:
                    sb.AppendLine("<table><thead><tr>");
                    foreach (var h in tb.Headers) sb.Append(inv, $"<th>{RenderInlines(MarkdownParser.ParseInlines(h))}</th>");
                    sb.AppendLine("</tr></thead><tbody>");
                    foreach (var r in tb.Rows)
                    {
                        sb.Append("<tr>");
                        foreach (var c in r) sb.Append(inv, $"<td>{RenderInlines(MarkdownParser.ParseInlines(c))}</td>");
                        sb.AppendLine("</tr>");
                    }
                    sb.AppendLine("</tbody></table>");
                    break;
                case CodeBlock cb: sb.AppendLine(inv, $"<pre><code>{WebUtility.HtmlEncode(cb.Code)}</code></pre>"); break;
                case HorizontalRuleBlock: sb.AppendLine("<hr>"); break;
            }
        }

        sb.AppendLine("</body></html>");
        var fullDest = Path.GetFullPath(destinationPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullDest) ?? ".");
        File.WriteAllText(fullDest, sb.ToString(), new UTF8Encoding(false));
    }

    private static string RenderInlines(IReadOnlyList<MarkdownInline> inlines)
    {
        var sb = new StringBuilder();
        foreach (var i in inlines)
        {
            sb.Append(i switch
            {
                TextInline t => WebUtility.HtmlEncode(t.Text),
                BoldInline b => $"<strong>{WebUtility.HtmlEncode(b.Text)}</strong>",
                ItalicInline it => $"<em>{WebUtility.HtmlEncode(it.Text)}</em>",
                StrikethroughInline st => $"<del>{WebUtility.HtmlEncode(st.Text)}</del>",
                CodeInline c => $"<code>{WebUtility.HtmlEncode(c.Text)}</code>",
                LinkInline lk => $"<a href=\"{WebUtility.HtmlEncode(lk.Url)}\">{WebUtility.HtmlEncode(lk.Text)}</a>",
                _ => string.Empty
            });
        }
        return sb.ToString();
    }
}
