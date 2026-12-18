using System.Text.RegularExpressions;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Folio.Docs.UI.Helpers;

/// <summary>
/// Lightweight, zero-dependency syntax tokenizer for Markdown fenced code blocks.
/// Supports C#, JSON, JavaScript/TypeScript, Python, SQL, and Bash.
/// </summary>
public static partial class SyntaxHighlighter
{
    private static readonly IBrush KeywordBrush = new SolidColorBrush(Color.Parse("#C084FC"));
    private static readonly IBrush StringBrush = new SolidColorBrush(Color.Parse("#86EFAC"));
    private static readonly IBrush CommentBrush = new SolidColorBrush(Color.Parse("#64748B"));
    private static readonly IBrush NumberBrush = new SolidColorBrush(Color.Parse("#FBBF24"));
    private static readonly IBrush TypeBrush = new SolidColorBrush(Color.Parse("#67E8F9"));

    private static readonly HashSet<string> CSharpKeywords = new(StringComparer.Ordinal)
    {
        "abstract","as","async","await","base","bool","break","byte","case","catch","char","checked","class","const",
        "continue","decimal","default","delegate","do","double","else","enum","event","explicit","extern","false",
        "finally","fixed","float","for","foreach","get","goto","if","implicit","in","init","int","interface","internal",
        "is","lock","long","namespace","new","null","object","operator","out","override","params","partial","private",
        "protected","public","readonly","record","ref","required","return","sbyte","sealed","set","short","sizeof",
        "static","string","struct","switch","this","throw","true","try","typeof","uint","ulong","unchecked","unsafe",
        "ushort","using","var","virtual","void","volatile","when","where","while","yield"
    };

    private static readonly HashSet<string> JsKeywords = new(StringComparer.Ordinal)
    {
        "async","await","break","case","catch","class","const","continue","debugger","default","delete","do","else",
        "enum","export","extends","false","finally","for","from","function","if","implements","import","in","instanceof",
        "interface","let","new","null","of","private","protected","public","readonly","return","static","super","switch",
        "this","throw","true","try","type","typeof","undefined","var","void","while","yield"
    };

    private static readonly HashSet<string> PythonKeywords = new(StringComparer.Ordinal)
    {
        "and","as","assert","async","await","break","class","continue","def","del","elif","else","except","False",
        "finally","for","from","global","if","import","in","is","lambda","None","nonlocal","not","or","pass","raise",
        "return","True","try","while","with","yield"
    };

    private static readonly HashSet<string> SqlKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "select","from","where","insert","into","values","update","set","delete","create","table","drop","alter",
        "index","join","inner","left","right","outer","on","as","and","or","not","null","is","in","like","order",
        "by","group","having","limit","offset","distinct","count","sum","avg","min","max","case","when","then","else","end","union","all"
    };

    private static readonly HashSet<string> BashKeywords = new(StringComparer.Ordinal)
    {
        "if","then","else","elif","fi","for","in","do","done","while","case","esac","function","return","local",
        "export","echo","cd","ls","mkdir","rm","cp","mv","grep","sed","awk","cat","exit","true","false"
    };

    public static void PopulateInlines(InlineCollection inlines, string code, string? language, IBrush defaultBrush)
    {
        var lang = (language ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(code)) return;

        var isJson = lang is "json" or "jsonc";
        var hashComment = lang is "python" or "py" or "bash" or "sh" or "shell" or "yaml" or "yml";
        var dashComment = lang is "sql";
        var keywords = lang switch
        {
            "csharp" or "cs" or "c#" => CSharpKeywords,
            "js" or "javascript" or "ts" or "typescript" or "jsx" or "tsx" => JsKeywords,
            "python" or "py" => PythonKeywords,
            "sql" => SqlKeywords,
            "bash" or "sh" or "shell" => BashKeywords,
            _ => null
        };

        if (!isJson && keywords is null)
        {
            inlines.Add(new Run(code) { Foreground = defaultBrush });
            return;
        }

        var regex = isJson ? JsonRegex() : hashComment ? HashLangRegex() : dashComment ? SqlLangRegex() : CStyleLangRegex();
        var last = 0;

        foreach (Match m in regex.Matches(code))
        {
            if (m.Index > last)
                inlines.Add(new Run(code[last..m.Index]) { Foreground = defaultBrush });

            var tok = m.Value;
            IBrush brush = defaultBrush;

            if (isJson)
            {
                if (m.Groups["str"].Success)
                {
                    var after = code.AsSpan(m.Index + m.Length).TrimStart();
                    brush = after.Length > 0 && after[0] == ':' ? TypeBrush : StringBrush;
                }
                else if (m.Groups["num"].Success) brush = NumberBrush;
                else if (m.Groups["kw"].Success) brush = KeywordBrush;
            }
            else if (m.Groups["cmt"].Success)
            {
                brush = CommentBrush;
            }
            else if (m.Groups["str"].Success)
            {
                brush = StringBrush;
            }
            else if (m.Groups["num"].Success)
            {
                brush = NumberBrush;
            }
            else if (m.Groups["id"].Success)
            {
                if (keywords!.Contains(tok))
                    brush = KeywordBrush;
                else if (lang is "csharp" or "cs" or "c#" or "ts" or "typescript" && tok.Length > 1 && char.IsUpper(tok[0]))
                    brush = TypeBrush;
            }

            inlines.Add(new Run(tok) { Foreground = brush });
            last = m.Index + m.Length;
        }

        if (last < code.Length)
            inlines.Add(new Run(code[last..]) { Foreground = defaultBrush });
    }

    [GeneratedRegex(@"(?<cmt>//[^\n]*|/\*[\s\S]*?\*/)|(?<str>""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*')|(?<num>\b\d+(?:\.\d+)?[fFdDmMlLuU]?\b)|(?<id>\b[A-Za-z_][A-Za-z0-9_]*\b)")]
    private static partial Regex CStyleLangRegex();

    [GeneratedRegex(@"(?<cmt>#[^\n]*)|(?<str>""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*')|(?<num>\b\d+(?:\.\d+)?\b)|(?<id>\b[A-Za-z_][A-Za-z0-9_]*\b)")]
    private static partial Regex HashLangRegex();

    [GeneratedRegex(@"(?<cmt>--[^\n]*|/\*[\s\S]*?\*/)|(?<str>'(?:''|[^'])*')|(?<num>\b\d+(?:\.\d+)?\b)|(?<id>\b[A-Za-z_][A-Za-z0-9_]*\b)")]
    private static partial Regex SqlLangRegex();

    [GeneratedRegex(@"(?<str>""(?:\\.|[^""\\])*"")|(?<num>-?\b\d+(?:\.\d+)?(?:[eE][+-]?\d+)?\b)|(?<kw>\b(?:true|false|null)\b)")]
    private static partial Regex JsonRegex();
}
