using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Folio.Writer.Core.Models;

namespace Folio.Writer.UI.ViewModels;

public sealed partial class WriterTableCellViewModel : ObservableObject
{
    private readonly Action<int, int, string> _onValueChanged;
    private static readonly IBrush BodyBg = Brushes.Transparent;

    [ObservableProperty]
    private string _value;

    public WriterTableCellViewModel(int row, int column, string value, bool isHeader, bool isStriped, bool isDarkPaper, string headerFillHex, Thickness borderThickness, Action<int, int, string> onValueChanged)
    {
        Row = row;
        Column = column;
        _value = value;
        IsHeader = isHeader;
        CellBorderThickness = borderThickness;
        _onValueChanged = onValueChanged;
        if (isHeader)
        {
            if (isDarkPaper)
                CellBackground = new SolidColorBrush(Color.Parse("#263042"));
            else
            {
                try { CellBackground = new SolidColorBrush(Color.Parse(headerFillHex)); }
                catch { CellBackground = new SolidColorBrush(Color.Parse("#F1F5F9")); }
            }
        }
        else if (isStriped)
        {
            CellBackground = new SolidColorBrush(Color.Parse(isDarkPaper ? "#1F2633" : "#F8FAFC"));
        }
        else
        {
            CellBackground = BodyBg;
        }
        CellForeground = new SolidColorBrush(Color.Parse(isDarkPaper ? "#E2E8F0" : "#0F172A"));
    }

    public int Row { get; }
    public int Column { get; }
    public bool IsHeader { get; }
    public FontWeight CellFontWeight => IsHeader ? FontWeight.SemiBold : FontWeight.Normal;
    public IBrush CellBackground { get; }
    public IBrush CellForeground { get; }
    public Thickness CellBorderThickness { get; }

    partial void OnValueChanged(string value) => _onValueChanged(Row, Column, value ?? string.Empty);
}

public sealed partial class WriterBlockViewModel : ObservableObject, IDisposable
{
    private readonly Action _onChanged;
    private readonly Func<bool> _isTrackChanges;
    private bool _suppressNotify;

    [ObservableProperty]
    private string _text;

    [ObservableProperty]
    private string _imageCaption;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRichPreview))]
    [NotifyPropertyChangedFor(nameof(ShowPlainEditor))]
    [NotifyPropertyChangedFor(nameof(EditorForeground))]
    [NotifyPropertyChangedFor(nameof(ShowDropCapGlyph))]
    [NotifyPropertyChangedFor(nameof(DisplayEditorText))]
    private bool _isActive;

    [ObservableProperty]
    private int _runsVersion;

    [ObservableProperty]
    private string _listMarker = string.Empty;

    [ObservableProperty]
    private double _lineSpacing = 1.45;

    [ObservableProperty]
    private string _lineNumberLabel = string.Empty;

    [ObservableProperty]
    private bool _showFormattingMarks;

    [ObservableProperty]
    private bool _isDarkPaper;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectivePreviewRuns))]
    private bool _hideRevisionMarkup;

    public Thickness TableOuterBorderThickness => Model.TableBorderPreset switch
    {
        WriterTableBorderPreset.None => new Thickness(0),
        WriterTableBorderPreset.HeaderOnly => new Thickness(0),
        WriterTableBorderPreset.Outer => new Thickness(1),
        _ => new Thickness(1, 1, 0, 0)
    };

    public WriterBlockViewModel(WriterBlock model, double lineSpacing, Action onChanged, Func<bool>? isTrackChanges = null)
    {
        Model = model;
        _text = model.Text;
        _imageCaption = model.ImageCaption;
        _lineSpacing = lineSpacing;
        _onChanged = onChanged;
        _isTrackChanges = isTrackChanges ?? (() => false);
        RebuildTableCells();
    }

    public WriterBlock Model { get; }
    public ObservableCollection<WriterTableCellViewModel> TableCells { get; } = [];

    public int ColumnCount => Model.TableRows.Count == 0 ? 1 : Math.Max(1, Model.TableRows.Max(r => r.Count));

    public bool IsDivider => Model.Kind == WriterBlockKind.Divider;
    public bool IsPageBreak => Model.Kind == WriterBlockKind.PageBreak;
    public bool IsTable => Model.Kind == WriterBlockKind.Table;
    public bool IsImage => Model.Kind == WriterBlockKind.Image;
    public bool IsTextBlock => !IsDivider && !IsPageBreak && !IsTable && !IsImage;
    public bool HasRichRuns => Model.HasRichRuns;
    public IReadOnlyList<WriterInlineRun> RichRuns => Model.Runs;
    public double FirstLineIndentPixels => Math.Round(Model.FirstLineIndentPt * (96.0 / 72.0), 1);
    public IReadOnlyList<double> TabStopsPt => Model.TabStopsPt;
    // True WYSIWYG overlay for uniform-metric inline styles (color/highlight/underline/strike/revision),
    // automatically switching to crisp direct TextBox rendering when actively editing a block whose
    // FirstLineIndent, tabs, or mixed bold/italic/script metrics would otherwise offset the caret.
    private bool HasMetricShiftingFormatting =>
        Model.FirstLineIndentPt > 0.5
        || (!string.IsNullOrEmpty(Text) && Text.Contains('\t', StringComparison.Ordinal))
        || Model.Runs.Any(r => r.Bold || r.Italic || r.ScriptMode != WriterScriptMode.Normal);

    public bool ShowRichPreview =>
        IsTextBlock
        && (HasRichRuns || Model.Underline || Model.Strikethrough || Model.FirstLineIndentPt > 0.5 || Model.TabStopsPt.Count > 0)
        && !(IsActive && HasMetricShiftingFormatting);

    public bool ShowPlainEditor => IsTextBlock;
    public IBrush EditorForeground => ShowRichPreview ? Brushes.Transparent : AvaloniaForeground;
    public bool IsListItem => Model.Kind is WriterBlockKind.BulletItem or WriterBlockKind.NumberedItem;
    public bool IsQuote => Model.Kind == WriterBlockKind.Quote;
    public bool IsCallout => Model.Kind == WriterBlockKind.Callout;
    public bool HasDropCap => Model.DropCap && IsTextBlock && !string.IsNullOrWhiteSpace(Text) && Text.TrimStart().Length > 1;
    public string DropCapLetter => HasDropCap ? Text.TrimStart()[..1].ToUpperInvariant() : string.Empty;
    public string DisplayEditorText
    {
        get => HasDropCap && !IsActive ? Text.TrimStart()[1..] : Text;
        set => Text = value;
    }
    public bool ShowDropCapGlyph => HasDropCap && !IsActive;
    public bool IsUnderlined => Model.Underline;
    public bool IsStruck => Model.Strikethrough;

    public IBrush CalloutBackground => IsCallout
        ? (IsDarkPaper
            ? Model.CalloutTone switch
            {
                "Tip" => new SolidColorBrush(Color.Parse("#132E27")),
                "Warning" => new SolidColorBrush(Color.Parse("#332610")),
                "Sidebar" => new SolidColorBrush(Color.Parse("#222836")),
                _ => new SolidColorBrush(Color.Parse("#1A2740"))
            }
            : Model.CalloutTone switch
            {
                "Tip" => new SolidColorBrush(Color.Parse("#ECFDF5")),
                "Warning" => new SolidColorBrush(Color.Parse("#FEF3C7")),
                "Sidebar" => new SolidColorBrush(Color.Parse("#F1F5F9")),
                _ => new SolidColorBrush(Color.Parse("#EFF6FF"))
            })
        : Brushes.Transparent;

    public IBrush CaretBrush => new SolidColorBrush(Color.Parse(IsDarkPaper ? "#F1F5F9" : "#0F172A"));

    public IBrush BlockAccentBorderBrush => IsCallout
        ? Model.CalloutTone switch
        {
            "Tip" => new SolidColorBrush(Color.Parse("#10B981")),
            "Warning" => new SolidColorBrush(Color.Parse("#F59E0B")),
            "Sidebar" => new SolidColorBrush(Color.Parse("#64748B")),
            _ => new SolidColorBrush(Color.Parse("#3B82F6"))
        }
        : new SolidColorBrush(Color.Parse("#6366F1"));

    public IReadOnlyList<WriterInlineRun> EffectivePreviewRuns
    {
        get
        {
            if (!Model.HasRichRuns)
                return [new WriterInlineRun(Model.Text ?? string.Empty, Model.Bold, Model.Italic, Model.Underline, Model.Strikethrough, Model.TextColorHex)];
            if (!HideRevisionMarkup)
                return Model.Runs;
            return Model.Runs
                .Where(r => r.RevisionKind != WriterRevisionKind.Deleted)
                .Select(r => r.RevisionKind == WriterRevisionKind.Inserted ? r with { RevisionKind = WriterRevisionKind.None } : r)
                .ToList();
        }
    }

    public double ImageMaxWidth => Math.Round(600.0 * (Math.Clamp(Model.ImageWidthPercent, 20.0, 100.0) / 100.0));
    public HorizontalAlignment ImageHorizontalAlignment => Model.Alignment switch
    {
        WriterAlignment.Left => HorizontalAlignment.Left,
        WriterAlignment.Right => HorizontalAlignment.Right,
        _ => HorizontalAlignment.Center
    };

    private Avalonia.Media.Imaging.Bitmap? _cachedBitmap;
    public Avalonia.Media.Imaging.Bitmap? ImageBitmap
    {
        get
        {
            if (!IsImage || Model.ImageBytes is not { Length: > 0 }) return null;
            if (_cachedBitmap is null)
            {
                try
                {
                    using var ms = new MemoryStream(Model.ImageBytes);
                    _cachedBitmap = new Avalonia.Media.Imaging.Bitmap(ms);
                }
                catch { return null; }
            }
            return _cachedBitmap;
        }
    }

    public FontFamily AvaloniaFontFamily => Model.FontFamily switch
    {
        "Georgia" => new FontFamily("Georgia, Times New Roman, serif"),
        "Times New Roman" => new FontFamily("Times New Roman, Georgia, serif"),
        "Consolas" => new FontFamily("Cascadia Code, Consolas, Menlo, monospace"),
        "Inter" => new FontFamily("Inter, Segoe UI, sans-serif"),
        "Segoe UI" or "" or null => new FontFamily("Segoe UI, Inter, Arial, sans-serif"),
        _ => new FontFamily($"{Model.FontFamily}, Segoe UI, sans-serif")
    };

    public double DisplayFontSize => Math.Round(Model.FontSize * 1.24, 1);
    public double DisplayLineHeight => Math.Round(DisplayFontSize * LineSpacing, 1);
    public FontWeight AvaloniaFontWeight => Model.Bold ? FontWeight.Bold : FontWeight.Normal;
    public FontStyle AvaloniaFontStyle => Model.Italic ? FontStyle.Italic : FontStyle.Normal;

    public IBrush AvaloniaForeground
    {
        get
        {
            if (IsDarkPaper)
                return new SolidColorBrush(Color.Parse("#E2E8F0"));
            try { return new SolidColorBrush(Color.Parse(Model.TextColorHex)); }
            catch { return new SolidColorBrush(Color.Parse("#111827")); }
        }
    }

    public TextAlignment AvaloniaTextAlignment => Model.Alignment switch
    {
        WriterAlignment.Center => TextAlignment.Center,
        WriterAlignment.Right => TextAlignment.Right,
        WriterAlignment.Justify => TextAlignment.Justify,
        _ => TextAlignment.Left
    };

    public Thickness BlockMargin
    {
        get
        {
            var indentLeft = Math.Clamp(Model.IndentLevel, 0, 3) * 24.0;
            var baseMargin = Model.Kind switch
            {
                WriterBlockKind.Title => new Thickness(0, 0, 0, 4),
                WriterBlockKind.Subtitle => new Thickness(0, 0, 0, 12),
                WriterBlockKind.Heading1 => new Thickness(0, 18, 0, 6),
                WriterBlockKind.Heading2 => new Thickness(0, 14, 0, 4),
                WriterBlockKind.Heading3 => new Thickness(0, 10, 0, 3),
                WriterBlockKind.Quote => new Thickness(0, 8, 0, 10),
                WriterBlockKind.BulletItem or WriterBlockKind.NumberedItem => new Thickness(14, 1, 0, 3),
                WriterBlockKind.Divider => new Thickness(0, 10, 0, 12),
                WriterBlockKind.PageBreak => new Thickness(0, 18, 0, 18),
                WriterBlockKind.Table => new Thickness(0, 10, 0, 14),
                _ => new Thickness(0, 2, 0, 8)
            };
            var top = Model.SpacingBeforePt ?? baseMargin.Top;
            var bottom = Model.SpacingAfterPt ?? baseMargin.Bottom;
            return new Thickness(baseMargin.Left + indentLeft, top, baseMargin.Right, bottom);
        }
    }

    public Thickness QuoteBorderThickness => IsQuote || IsCallout ? new Thickness(3, 0, 0, 0) : new Thickness(0);
    public Thickness QuotePadding => IsCallout ? new Thickness(14, 10, 12, 10) : IsQuote ? new Thickness(14, 4, 4, 4) : new Thickness(0);

    partial void OnIsDarkPaperChanged(bool value)
    {
        OnPropertyChanged(nameof(AvaloniaForeground));
        OnPropertyChanged(nameof(CalloutBackground));
        OnPropertyChanged(nameof(CaretBrush));
        if (IsTable) RebuildTableCells();
    }

    public string Watermark => Model.Kind switch
    {
        WriterBlockKind.Title => "Document Title",
        WriterBlockKind.Subtitle => "Subtitle",
        WriterBlockKind.Heading1 => "Heading 1",
        WriterBlockKind.Heading2 => "Heading 2",
        WriterBlockKind.Heading3 => "Heading 3",
        WriterBlockKind.Quote => "Quote...",
        WriterBlockKind.BulletItem or WriterBlockKind.NumberedItem => "List item",
        _ => "Start writing..."
    };

    partial void OnTextChanged(string value)
    {
        if (_suppressNotify) return;
        var track = _isTrackChanges();
        Model.UpdateTextPreservingRuns(value ?? string.Empty, trackChanges: track, author: Environment.UserName);
        if (Model.HasRichRuns || Model.FirstLineIndentPt > 0.5 || Model.TabStopsPt.Count > 0)
        {
            RunsVersion++;
            OnPropertyChanged(nameof(HasRichRuns));
            OnPropertyChanged(nameof(EffectivePreviewRuns));
            OnPropertyChanged(nameof(ShowRichPreview));
            OnPropertyChanged(nameof(EditorForeground));
        }
        OnPropertyChanged(nameof(HasDropCap));
        OnPropertyChanged(nameof(ShowDropCapGlyph));
        OnPropertyChanged(nameof(DropCapLetter));
        OnPropertyChanged(nameof(DisplayEditorText));
        _onChanged();
    }

    partial void OnImageCaptionChanged(string value)
    {
        if (_suppressNotify) return;
        Model.ImageCaption = value ?? string.Empty;
        _onChanged();
    }

    partial void OnLineSpacingChanged(double value) => OnPropertyChanged(nameof(DisplayLineHeight));

    public void SetTextSilently(string value)
    {
        _suppressNotify = true;
        Text = value;
        Model.Text = value;
        _suppressNotify = false;
    }

    public void RebuildTableCells()
    {
        TableCells.Clear();
        if (Model.Kind != WriterBlockKind.Table)
        {
            OnPropertyChanged(nameof(ColumnCount));
            return;
        }

        var cols = Math.Max(1, Model.TableRows.Count > 0 ? Model.TableRows.Max(r => r.Count) : 3);
        foreach (var row in Model.TableRows)
        {
            while (row.Count < cols) row.Add(string.Empty);
        }

        for (var r = 0; r < Model.TableRows.Count; r++)
        {
            for (var c = 0; c < cols; c++)
            {
                var isHdr = Model.TableHasHeaderRow && r == 0;
                var isStriped = Model.TableStripedRows && !isHdr && (r % 2 == 0);
                var cellBorder = Model.TableBorderPreset switch
                {
                    WriterTableBorderPreset.None => new Thickness(0),
                    WriterTableBorderPreset.Outer => new Thickness(0),
                    WriterTableBorderPreset.HeaderOnly => isHdr ? new Thickness(0, 0, 0, 1.5) : new Thickness(0),
                    _ => new Thickness(0, 0, 1, 1)
                };
                TableCells.Add(new WriterTableCellViewModel(r, c, Model.TableRows[r][c], isHdr, isStriped, IsDarkPaper, Model.TableHeaderFillHex, cellBorder, OnTableCellChanged));
            }
        }
        OnPropertyChanged(nameof(ColumnCount));
        OnPropertyChanged(nameof(TableOuterBorderThickness));
    }

    private void OnTableCellChanged(int row, int col, string val)
    {
        if (row < Model.TableRows.Count && col < Model.TableRows[row].Count)
        {
            Model.TableRows[row][col] = val;
            _onChanged();
        }
    }

    public void RefreshVisuals()
    {
        _suppressNotify = true;
        Text = Model.Text;
        ImageCaption = Model.ImageCaption;
        _suppressNotify = false;

        OnPropertyChanged(nameof(IsDivider));
        OnPropertyChanged(nameof(IsPageBreak));
        OnPropertyChanged(nameof(IsTable));
        OnPropertyChanged(nameof(IsImage));
        OnPropertyChanged(nameof(IsTextBlock));
        OnPropertyChanged(nameof(IsListItem));
        OnPropertyChanged(nameof(IsQuote));
        OnPropertyChanged(nameof(IsCallout));
        OnPropertyChanged(nameof(HasDropCap));
        OnPropertyChanged(nameof(ShowDropCapGlyph));
        OnPropertyChanged(nameof(DropCapLetter));
        OnPropertyChanged(nameof(DisplayEditorText));
        OnPropertyChanged(nameof(CalloutBackground));
        OnPropertyChanged(nameof(BlockAccentBorderBrush));
        OnPropertyChanged(nameof(CaretBrush));
        OnPropertyChanged(nameof(IsUnderlined));
        OnPropertyChanged(nameof(IsStruck));
        RunsVersion++;
        OnPropertyChanged(nameof(HasRichRuns));
        OnPropertyChanged(nameof(RichRuns));
        OnPropertyChanged(nameof(EffectivePreviewRuns));
        OnPropertyChanged(nameof(FirstLineIndentPixels));
        OnPropertyChanged(nameof(TabStopsPt));
        OnPropertyChanged(nameof(ShowRichPreview));
        OnPropertyChanged(nameof(ShowPlainEditor));
        OnPropertyChanged(nameof(EditorForeground));
        OnPropertyChanged(nameof(ImageMaxWidth));
        OnPropertyChanged(nameof(ImageHorizontalAlignment));
        OnPropertyChanged(nameof(AvaloniaFontFamily));
        OnPropertyChanged(nameof(DisplayFontSize));
        OnPropertyChanged(nameof(DisplayLineHeight));
        OnPropertyChanged(nameof(AvaloniaFontWeight));
        OnPropertyChanged(nameof(AvaloniaFontStyle));
        OnPropertyChanged(nameof(AvaloniaForeground));
        OnPropertyChanged(nameof(AvaloniaTextAlignment));
        OnPropertyChanged(nameof(BlockMargin));
        OnPropertyChanged(nameof(QuoteBorderThickness));
        OnPropertyChanged(nameof(QuotePadding));
        OnPropertyChanged(nameof(Watermark));
        OnPropertyChanged(nameof(ColumnCount));
    }

    public void Dispose()
    {
        _cachedBitmap?.Dispose();
        _cachedBitmap = null;
    }
}
