namespace Folio.Docs.Core.Models;

public enum TableColumnAlignment
{
    Left,
    Center,
    Right
}

public abstract record MarkdownInline;
public sealed record TextInline(string Text) : MarkdownInline;
public sealed record BoldInline(string Text, IReadOnlyList<MarkdownInline>? Children = null) : MarkdownInline;
public sealed record ItalicInline(string Text, IReadOnlyList<MarkdownInline>? Children = null) : MarkdownInline;
public sealed record BoldItalicInline(string Text, IReadOnlyList<MarkdownInline>? Children = null) : MarkdownInline;
public sealed record StrikethroughInline(string Text, IReadOnlyList<MarkdownInline>? Children = null) : MarkdownInline;
public sealed record CodeInline(string Text) : MarkdownInline;
public sealed record LinkInline(string Text, string Url) : MarkdownInline;
public sealed record WikiLinkInline(string Target, string Display) : MarkdownInline;
public sealed record ImageInline(string AltText, string Source) : MarkdownInline;
public sealed record TransclusionInline(string Target, string? Heading = null) : MarkdownInline;
public sealed record FootnoteRefInline(string Id) : MarkdownInline;
public sealed record HighlightInline(string Text, IReadOnlyList<MarkdownInline>? Children = null) : MarkdownInline;
public sealed record SuperscriptInline(string Text) : MarkdownInline;
public sealed record SubscriptInline(string Text) : MarkdownInline;
public sealed record MathInline(string Expression) : MarkdownInline;

public sealed record TaskListItem(bool IsChecked, IReadOnlyList<MarkdownInline> Inlines);
public sealed record TocHeading(string Title, int Level, int LineIndex);

public abstract record MarkdownBlock;
public sealed record FrontmatterBlock(IReadOnlyList<KeyValuePair<string, string>> Fields) : MarkdownBlock;
public sealed record HeadingBlock(int Level, IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;
public sealed record ParagraphBlock(IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;
public sealed record BulletListBlock(IReadOnlyList<IReadOnlyList<MarkdownInline>> Items, IReadOnlyList<int>? IndentLevels = null) : MarkdownBlock;
public sealed record OrderedListBlock(IReadOnlyList<IReadOnlyList<MarkdownInline>> Items, IReadOnlyList<int>? IndentLevels = null) : MarkdownBlock;
public sealed record TaskListBlock(IReadOnlyList<TaskListItem> Items) : MarkdownBlock;
public sealed record TableBlock(
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    IReadOnlyList<TableColumnAlignment>? Alignments = null) : MarkdownBlock;
public sealed record CodeBlock(string Language, string Code) : MarkdownBlock;
public sealed record MathBlock(string Expression) : MarkdownBlock;
public sealed record QuoteBlock(IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;
public sealed record CalloutBlock(
    string Kind,
    IReadOnlyList<MarkdownInline> Inlines,
    string? Title = null,
    bool IsCollapsible = false,
    bool DefaultExpanded = true) : MarkdownBlock;
public sealed record FootnoteDefinitionBlock(string Id, IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;
public sealed record ImageBlock(string AltText, string Source) : MarkdownBlock;
public sealed record TransclusionBlock(string Target, string? Heading = null) : MarkdownBlock;
public sealed record HorizontalRuleBlock : MarkdownBlock;

public sealed record DocumentStats(int Words, int Characters, int Lines, int ReadingMinutes);
