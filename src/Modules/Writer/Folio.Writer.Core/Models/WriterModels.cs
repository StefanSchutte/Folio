namespace Folio.Writer.Core.Models;

public enum WriterBlockKind
{
    Title,
    Subtitle,
    Heading1,
    Heading2,
    Heading3,
    Paragraph,
    Quote,
    BulletItem,
    NumberedItem,
    Divider,
    Table,
    Image
}

public enum WriterAlignment
{
    Left,
    Center,
    Right
}

public sealed record WriterStats(int Words, int Characters, int Blocks, int EstimatedPages);

public sealed class WriterBlock
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public WriterBlockKind Kind { get; set; } = WriterBlockKind.Paragraph;
    public string Text { get; set; } = string.Empty;
    public string FontFamily { get; set; } = "Segoe UI";
    public double FontSize { get; set; } = 11.5;
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public bool Underline { get; set; }
    public bool Strikethrough { get; set; }
    public string TextColorHex { get; set; } = "#111827";
    public WriterAlignment Alignment { get; set; } = WriterAlignment.Left;
    public List<List<string>> TableRows { get; set; } = [];
    public byte[]? ImageBytes { get; set; }

    public static WriterBlock Create(WriterBlockKind kind, string text = "")
    {
        var block = new WriterBlock { Kind = kind, Text = text };
        ApplyKindDefaults(block, kind);
        if (kind == WriterBlockKind.Table && block.TableRows.Count == 0)
        {
            block.TableRows =
            [
                ["Column 1", "Column 2", "Column 3"],
                ["", "", ""],
                ["", "", ""]
            ];
        }
        return block;
    }

    public static void ApplyKindDefaults(WriterBlock block, WriterBlockKind kind)
    {
        block.Kind = kind;
        switch (kind)
        {
            case WriterBlockKind.Title:
                block.FontSize = 26;
                block.Bold = true;
                block.Italic = false;
                block.TextColorHex = "#0F172A";
                break;
            case WriterBlockKind.Subtitle:
                block.FontSize = 13.5;
                block.Bold = false;
                block.Italic = false;
                block.TextColorHex = "#475569";
                break;
            case WriterBlockKind.Heading1:
                block.FontSize = 18;
                block.Bold = true;
                block.Italic = false;
                block.TextColorHex = "#0F172A";
                break;
            case WriterBlockKind.Heading2:
                block.FontSize = 14.5;
                block.Bold = true;
                block.Italic = false;
                block.TextColorHex = "#1E293B";
                break;
            case WriterBlockKind.Heading3:
                block.FontSize = 12.5;
                block.Bold = true;
                block.Italic = false;
                block.TextColorHex = "#334155";
                break;
            case WriterBlockKind.Quote:
                block.FontSize = 11.5;
                block.Bold = false;
                block.Italic = true;
                block.TextColorHex = "#475569";
                break;
            case WriterBlockKind.Divider:
                block.Text = string.Empty;
                block.FontSize = 11.5;
                block.Bold = false;
                block.Italic = false;
                break;
            case WriterBlockKind.Table:
                block.FontSize = 10.5;
                block.Bold = false;
                block.Italic = false;
                block.TextColorHex = "#111827";
                break;
            default:
                block.FontSize = 11.5;
                block.Bold = false;
                block.Italic = false;
                block.TextColorHex = "#111827";
                break;
        }
    }

    public WriterBlock Clone()
    {
        return new WriterBlock
        {
            Kind = Kind,
            Text = Text,
            FontFamily = FontFamily,
            FontSize = FontSize,
            Bold = Bold,
            Italic = Italic,
            Underline = Underline,
            Strikethrough = Strikethrough,
            TextColorHex = TextColorHex,
            Alignment = Alignment,
            TableRows = TableRows.Select(r => new List<string>(r)).ToList(),
            ImageBytes = ImageBytes is not null ? (byte[])ImageBytes.Clone() : null
        };
    }
}

public sealed class WriterDocumentModel
{
    public string Title { get; set; } = "Untitled Document";
    public string HeaderText { get; set; } = string.Empty;
    public string FooterText { get; set; } = string.Empty;
    public bool ShowPageNumbers { get; set; } = true;
    public double LineSpacing { get; set; } = 1.45;
    public List<WriterBlock> Blocks { get; } = [];

    public WriterStats ComputeStats()
    {
        var words = 0;
        var chars = 0;

        foreach (var block in Blocks)
        {
            if (block.Kind == WriterBlockKind.Table)
            {
                foreach (var row in block.TableRows)
                {
                    foreach (var cell in row)
                    {
                        CountText(cell, ref words, ref chars);
                    }
                }
            }
            else if (block.Kind is not (WriterBlockKind.Divider or WriterBlockKind.Image))
            {
                CountText(block.Text, ref words, ref chars);
            }
        }

        var pages = Math.Max(1, (int)Math.Ceiling(words / 380.0));
        return new WriterStats(words, chars, Blocks.Count, pages);
    }

    private static void CountText(string? text, ref int words, ref int chars)
    {
        if (string.IsNullOrEmpty(text))
            return;

        chars += text.Length;
        var inWord = false;
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch))
            {
                if (!inWord) { words++; inWord = true; }
            }
            else if (ch is not ('\'' or '-'))
            {
                inWord = false;
            }
        }
    }
}
