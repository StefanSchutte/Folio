namespace Folio.Docs.Core.Models;

public abstract record MarkdownInline;
public sealed record TextInline(string Text) : MarkdownInline;
public sealed record BoldInline(string Text) : MarkdownInline;
public sealed record ItalicInline(string Text) : MarkdownInline;
public sealed record CodeInline(string Text) : MarkdownInline;

public abstract record MarkdownBlock;
public sealed record HeadingBlock(int Level, IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;
public sealed record ParagraphBlock(IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;
public sealed record BulletListBlock(IReadOnlyList<IReadOnlyList<MarkdownInline>> Items) : MarkdownBlock;
public sealed record OrderedListBlock(IReadOnlyList<IReadOnlyList<MarkdownInline>> Items) : MarkdownBlock;
public sealed record CodeBlock(string Language, string Code) : MarkdownBlock;
public sealed record QuoteBlock(IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;
public sealed record HorizontalRuleBlock : MarkdownBlock;

public sealed record DocumentStats(int Words, int Characters, int Lines, int ReadingMinutes);
